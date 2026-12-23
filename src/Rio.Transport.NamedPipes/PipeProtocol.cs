using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rio.Contracts;

namespace Rio.Transport.NamedPipes;

public sealed class NamedPipeServer(
    IRioRequestHandler handler,
    ILogger<NamedPipeServer> logger,
    string pipeName = Protocol.PipeName) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                4,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                4_096,
                4_096);
            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                await HandleConnectionAsync(pipe, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException exception)
            {
                logger.LogWarning("Named-pipe connection failed: {ErrorType}", exception.GetType().Name);
            }
            catch (JsonException)
            {
                logger.LogWarning("Named-pipe request contained invalid JSON.");
            }
            catch (Exception exception)
            {
                logger.LogError("Named-pipe request failed safely: {ErrorType}", exception.GetType().Name);
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken hostToken)
    {
        IpcResponseEnvelope response;
        string requestId = "invalid";
        int? requestVersion = null;
        try
        {
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            var payload = await PipeFrames.ReadAsync(pipe, readTimeout.Token).ConfigureAwait(false);
            if (PipeFrames.HasBufferedBytes(pipe))
            {
                throw new InvalidDataException("Frame has trailing bytes.");
            }

            var request = DeserializeStrictEnvelope(payload);
            if (request is null)
            {
                throw new InvalidDataException("Request envelope is empty.");
            }

            requestId = request.RequestId;
            requestVersion = request.ProtocolVersion;
            var validation = ValidateEnvelope(request);
            if (validation is not null)
            {
                response = Error(EffectiveVersion(), requestId, validation.Code, validation.Message);
            }
            else
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
                var remaining = request.DeadlineUtc - DateTimeOffset.UtcNow;
                deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
                try
                {
                    response = await handler.HandleAsync(request, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
                {
                    response = Error(EffectiveVersion(), requestId, "deadline_exceeded",
                        "Request deadline expired.");
                }
            }
        }
        catch (InvalidDataException exception)
        {
            response = Error(EffectiveVersion(), requestId,
                exception.Message.Contains("large", StringComparison.OrdinalIgnoreCase)
                    ? "frame_too_large" : "invalid_frame", "Request frame was invalid.");
        }
        catch (JsonException)
        {
            response = Error(EffectiveVersion(), requestId, "invalid_json", "Request JSON was invalid.");
        }
        catch (DecoderFallbackException)
        {
            response = Error(EffectiveVersion(), requestId, "invalid_frame",
                "Request frame was not valid UTF-8.");
        }
        catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
        {
            response = Error(EffectiveVersion(), requestId, "deadline_exceeded",
                "Request frame was not received in time.");
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, ContractJson.Options);
        if (bytes.Length > Protocol.MaxResultBytes)
        {
            response = Error(EffectiveVersion(), requestId, "internal_error",
                "Response exceeded the allowed size.");
            bytes = JsonSerializer.SerializeToUtf8Bytes(response, ContractJson.Options);
        }

        int EffectiveVersion() =>
            requestVersion is { } version && Protocol.IsSupportedVersion(version)
                ? version
                : Protocol.Version;

        await PipeFrames.WriteAsync(pipe, bytes, hostToken).ConfigureAwait(false);
    }

    private static IpcError? ValidateEnvelope(IpcRequestEnvelope request)
    {
        if (!Protocol.IsSupportedVersion(request.ProtocolVersion))
        {
            return new IpcError(Protocol.UnsupportedProtocol, "Protocol version is not supported.");
        }

        if (string.IsNullOrWhiteSpace(request.RequestId) || request.RequestId.Length > 128 ||
            string.IsNullOrWhiteSpace(request.Operation) || request.Operation.Length > 32)
        {
            return new IpcError("invalid_request", "Request envelope is invalid.");
        }

        var remaining = request.DeadlineUtc - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromSeconds(Protocol.MaxDeadlineSeconds))
        {
            return new IpcError("deadline_exceeded", "Request deadline is expired or exceeds the allowed duration.");
        }

        return null;
    }

    private static IpcRequestEnvelope? DeserializeStrictEnvelope(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Request envelope must be an object.");
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "protocolVersion", "requestId", "operation", "payload", "deadlineUtc"
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name))
            {
                throw new JsonException("Request envelope contains an unknown or duplicate field.");
            }
        }

        if (!allowed.SetEquals(seen))
        {
            throw new JsonException("Request envelope is missing required fields.");
        }

        return JsonSerializer.Deserialize<IpcRequestEnvelope>(payload, ContractJson.Options);
    }

    private static IpcResponseEnvelope Error(
        int protocolVersion,
        string requestId,
        string code,
        string message) =>
        new(protocolVersion, requestId, "error", null, new IpcError(code, message));
}

public static class PipeFrames
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        await ReadExactlyAsync(stream, prefix, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        if (length is 0 or > Protocol.MaxFrameBytes)
        {
            throw new InvalidDataException(length > Protocol.MaxFrameBytes
                ? "Frame is too large."
                : "Frame length is zero.");
        }

        var payload = new byte[(int)length];
        await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        _ = StrictUtf8.GetCharCount(payload);
        // Reject trailing bytes visible as part of the same complete frame write.
        // This is deliberately a snapshot: one connection carries one request, and
        // delayed writes are not awaited or interpreted as additional requests.
        if (stream.CanSeek && stream.Position != stream.Length)
        {
            throw new InvalidDataException("Frame has trailing bytes.");
        }

        return payload;
    }

    internal static bool HasBufferedBytes(NamedPipeServerStream pipe)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out var available, IntPtr.Zero))
        {
            throw new IOException("Could not inspect named-pipe frame boundary.", Marshal.GetLastWin32Error());
        }

        return available > 0;
    }

    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length is 0 or > Protocol.MaxFrameBytes)
        {
            throw new InvalidDataException("Response frame size is invalid.");
        }

        var prefix = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix, checked((uint)payload.Length));
        await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                throw new InvalidDataException("Frame was truncated.");
            }

            read += count;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekNamedPipe(
        SafePipeHandle pipe,
        IntPtr buffer,
        uint bufferSize,
        IntPtr bytesRead,
        out uint bytesAvailable,
        IntPtr bytesLeftThisMessage);
}

public sealed class NamedPipeClient(string pipeName = Protocol.PipeName)
{
    public async Task<IpcResponseEnvelope> SendAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        await using var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, ContractJson.Options);
            if (bytes.Length > Protocol.MaxFrameBytes)
            {
                throw new ArgumentException("Request exceeds the IPC frame limit.", nameof(request));
            }

            await PipeFrames.WriteAsync(pipe, bytes, timeout.Token).ConfigureAwait(false);
            var responseBytes = await PipeFrames.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
            var response = JsonSerializer.Deserialize<IpcResponseEnvelope>(responseBytes, ContractJson.Options)
                ?? throw new InvalidDataException("Runtime returned an empty response.");
            var expectedVersion = Protocol.IsSupportedVersion(request.ProtocolVersion)
                ? request.ProtocolVersion
                : Protocol.Version;
            if (response.ProtocolVersion != expectedVersion ||
                !StringComparer.Ordinal.Equals(response.RequestId, request.RequestId) ||
                response.Status is not ("ok" or "error") ||
                response.Status == "ok" && (response.Error is not null || response.Result is null) ||
                response.Status == "error" && (response.Error is null || response.Result is not null))
            {
                throw new InvalidDataException("Runtime response did not match the protocol contract.");
            }

            return response;
        }
        catch (TimeoutException exception)
        {
            throw new IOException("RIO runtime is unavailable (connection timed out).", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("RIO runtime is unavailable (connection timed out).", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new IOException("RIO runtime pipe access was denied.", exception);
        }
        catch (IOException exception) when (exception.Message.Contains("pipe", StringComparison.OrdinalIgnoreCase) ||
                                           exception.Message.Contains("server", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("RIO runtime is unavailable. Verify that the host is running.", exception);
        }
    }
}
