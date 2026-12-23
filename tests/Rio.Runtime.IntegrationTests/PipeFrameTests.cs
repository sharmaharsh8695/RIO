using System.Text;
using Rio.Contracts;
using Rio.Transport.NamedPipes;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class PipeFrameTests
{
    [Fact]
    public async Task FrameRoundTripsWithLengthPrefix()
    {
        await using var stream = new MemoryStream();
        var bytes = System.Text.Encoding.UTF8.GetBytes("{}");
        await PipeFrames.WriteAsync(stream, bytes, CancellationToken.None);
        stream.Position = 0;
        Assert.Equal(bytes, await PipeFrames.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task TruncatedFrameIsRejected()
    {
        await using var stream = new MemoryStream([2, 0, 0, 0, (byte)'{']);
        await Assert.ThrowsAsync<InvalidDataException>(() => PipeFrames.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task OversizedFrameIsRejectedBeforePayloadRead()
    {
        var length = BitConverter.GetBytes((uint)(Protocol.MaxFrameBytes + 1));
        await using var stream = new MemoryStream(length);
        await Assert.ThrowsAsync<InvalidDataException>(() => PipeFrames.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidUtf8FrameIsRejected()
    {
        await using var stream = new MemoryStream([1, 0, 0, 0, 0xFF]);
        await Assert.ThrowsAsync<DecoderFallbackException>(() => PipeFrames.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task TrailingBytesAfterDeclaredFrameAreRejected()
    {
        await using var stream = new MemoryStream([2, 0, 0, 0, (byte)'{', (byte)'}', (byte)'x']);
        await Assert.ThrowsAsync<InvalidDataException>(() => PipeFrames.ReadAsync(stream, CancellationToken.None));
    }
}
