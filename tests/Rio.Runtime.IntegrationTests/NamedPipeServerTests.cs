using System.Text.Json;
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Rio.Contracts;
using Rio.Transport.NamedPipes;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class NamedPipeServerTests
{
    [Fact]
    public async Task ClientAndServerExchangeCurrentUserFramedRequest()
    {
        var name = "rio-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(new EchoHandler(), NullLogger<NamedPipeServer>.Instance, name);
        await server.StartAsync(CancellationToken.None);
        try
        {
            var request = CreateRequest(Protocol.Version);
            var response = await new NamedPipeClient(name).SendAsync(request, CancellationToken.None);
            Assert.Equal("ok", response.Status);
            Assert.Equal(request.RequestId, response.RequestId);
            Assert.Equal("ready", response.Result?.GetProperty("state").GetString());
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task UnsupportedProtocolVersionReturnsTypedError(int protocolVersion)
    {
        var name = "rio-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(new EchoHandler(), NullLogger<NamedPipeServer>.Instance, name);
        await server.StartAsync(CancellationToken.None);
        try
        {
            var response = await new NamedPipeClient(name).SendAsync(CreateRequest(protocolVersion), CancellationToken.None);
            Assert.Equal("error", response.Status);
            Assert.Equal(Protocol.UnsupportedProtocol, response.Error?.Code);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void ProtocolNegotiationAdvertisesSupportedVersionsAndOperations()
    {
        Assert.Equal(2, Protocol.Version);
        Assert.Equal(1, Protocol.MinSupportedVersion);
        Assert.Equal(2, Protocol.MaxSupportedVersion);
        Assert.True(Protocol.IsSupportedVersion(1));
        Assert.True(Protocol.IsSupportedVersion(2));
        Assert.False(Protocol.IsSupportedVersion(Protocol.Version + 1));
        Assert.False(Protocol.IsSupportedVersion(0));
        Assert.Equal(
            new[] { "health", "submit-text", "get-task", "cancel-task" },
            Protocol.SupportedOperations);

        // A v1 caller never sees memory operations, even when the feature is enabled.
        Assert.Equal(Protocol.SupportedOperations, Protocol.GetSupportedOperations(1, memoryEnabled: true));
        Assert.Equal(Protocol.SupportedOperations, Protocol.GetSupportedOperations(2, memoryEnabled: false));

        var v2Enabled = Protocol.GetSupportedOperations(2, memoryEnabled: true);
        Assert.Equal(
            new[]
            {
                "health", "submit-text", "get-task", "cancel-task",
                "memory-list", "memory-get", "memory-update", "memory-confirm", "memory-delete",
                "memory-export"
            },
            v2Enabled);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    public async Task ExpiredAndExcessiveDeadlinesAreRejected(int offsetSeconds)
    {
        var name = "rio-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(new EchoHandler(), NullLogger<NamedPipeServer>.Instance, name);
        await server.StartAsync(CancellationToken.None);
        try
        {
            var request = CreateRequest(Protocol.Version) with
            {
                DeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(offsetSeconds)
            };
            var response = await new NamedPipeClient(name).SendAsync(request, CancellationToken.None);
            Assert.Equal("error", response.Status);
            Assert.Equal("deadline_exceeded", response.Error?.Code);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task NamedPipeRejectsBytesBeyondDeclaredFrame()
    {
        var name = "rio-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(new EchoHandler(), NullLogger<NamedPipeServer>.Instance, name);
        await server.StartAsync(CancellationToken.None);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(CancellationToken.None);
            var request = JsonSerializer.SerializeToUtf8Bytes(CreateRequest(Protocol.Version), ContractJson.Options);
            var frame = new byte[4 + request.Length + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)request.Length);
            request.CopyTo(frame, 4);
            frame[^1] = 0x7f;
            await pipe.WriteAsync(frame, CancellationToken.None);
            await pipe.FlushAsync();
            var responseBytes = await PipeFrames.ReadAsync(pipe, CancellationToken.None);
            var response = JsonSerializer.Deserialize<IpcResponseEnvelope>(responseBytes, ContractJson.Options)!;
            Assert.Equal("error", response.Status);
            Assert.Equal("invalid_frame", response.Error?.Code);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task NamedPipeReturnsTypedErrorsForMalformedJsonAndOversizedPrefix()
    {
        var name = "rio-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(new EchoHandler(), NullLogger<NamedPipeServer>.Instance, name);
        await server.StartAsync(CancellationToken.None);
        try
        {
            var malformed = await SendRawFrameAsync(name, Encoding.UTF8.GetBytes("{"));
            Assert.Equal("invalid_json", malformed.Error?.Code);

            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(CancellationToken.None);
            var prefix = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, Protocol.MaxFrameBytes + 1U);
            await pipe.WriteAsync(prefix, CancellationToken.None);
            await pipe.FlushAsync();
            var responseBytes = await PipeFrames.ReadAsync(pipe, CancellationToken.None);
            var oversized = JsonSerializer.Deserialize<IpcResponseEnvelope>(responseBytes, ContractJson.Options)!;
            Assert.Equal("frame_too_large", oversized.Error?.Code);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    private static async Task<IpcResponseEnvelope> SendRawFrameAsync(string name, byte[] payload)
    {
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(CancellationToken.None);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, checked((uint)payload.Length));
        payload.CopyTo(frame, 4);
        await pipe.WriteAsync(frame, CancellationToken.None);
        await pipe.FlushAsync();
        var response = await PipeFrames.ReadAsync(pipe, CancellationToken.None);
        return JsonSerializer.Deserialize<IpcResponseEnvelope>(response, ContractJson.Options)!;
    }

    private static IpcRequestEnvelope CreateRequest(int protocolVersion) =>
        new(protocolVersion, Guid.NewGuid().ToString("N"), Protocol.Health,
            JsonSerializer.SerializeToElement(new { }, ContractJson.Options), DateTimeOffset.UtcNow.AddSeconds(5));

    private sealed class EchoHandler : IRioRequestHandler
    {
        public Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken)
        {
            var result = JsonSerializer.SerializeToElement(new { state = "ready" }, ContractJson.Options);
            return Task.FromResult(new IpcResponseEnvelope(Protocol.Version, request.RequestId, "ok", result, null));
        }
    }
}
