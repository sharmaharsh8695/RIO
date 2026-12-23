using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Rio.Contracts;

namespace Rio.Providers.Ollama;

public sealed class OllamaModelProvider(HttpClient httpClient, OllamaOptions options) : IModelProvider
{
    // Structured RIO planning returns one compact JSON object (at most 8 steps). Typical
    // plans are well under this limit; 1,024 tokens is roughly 4 KiB of JSON and halves the
    // previous 2,048-token cap. The planner's 8,192-byte output cap remains the outer safety
    // bound, and an over-limit response is still handled as invalid model output.
    private const int PlanningOutputTokens = 1_024;

    public async Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return new ModelHealth(ModelProviderHealth.Disabled, "Live model integration is disabled.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.HealthTimeoutSeconds));
        try
        {
            using var response = await httpClient.GetAsync("api/tags", HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? new ModelHealth(ModelProviderHealth.Reachable)
                : new ModelHealth(ModelProviderHealth.Unavailable, "Ollama health endpoint returned an unsuccessful status.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ModelHealth(ModelProviderHealth.Unavailable, "Ollama health check timed out.");
        }
        catch (HttpRequestException)
        {
            return new ModelHealth(ModelProviderHealth.Unavailable, "Ollama is unavailable.");
        }
    }

    public async Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return ModelGeneration.Failure("provider_unavailable", "Live model integration is disabled.", true);
        }

        if (!StringComparer.Ordinal.Equals(request.ModelReference, options.ModelReference))
        {
            return ModelGeneration.Failure("provider_error", "Requested model reference is not configured.");
        }

        var now = DateTimeOffset.UtcNow;
        if (request.DeadlineUtc <= now)
        {
            return ModelGeneration.Failure("provider_timeout", "Model request deadline has expired.", true);
        }

        var prompt = string.Join("\n\n", request.Messages.Select(message => $"{message.Role}: {message.Content}"));
        if (StrictByteCount(prompt) > 32_768 || request.MaxOutputBytes is < 1 or > 8_192)
        {
            return ModelGeneration.Failure("request_too_large", "Model request exceeds configured limits.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.DeadlineUtc - now);
        var body = new
        {
            model = options.ModelReference,
            prompt,
            // RIO needs the JSON answer, not the model's internal reasoning trace. Explicitly
            // disabling thinking keeps structured planning bounded by the existing deadlines.
            think = false,
            stream = true,
            format = "json",
            options = new
            {
                num_ctx = options.MaxContextTokens,
                num_predict = PlanningOutputTokens,
                temperature = 0
            }
        };
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(body, ContractJson.Options);
        if (requestBytes.Length > 32_768)
        {
            return ModelGeneration.Failure("request_too_large", "Serialized Ollama request exceeds the UTF-8 byte limit.");
        }

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/generate")
            {
                Content = new ByteArrayContent(requestBytes)
            };
            message.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            using var response = await httpClient.SendAsync(
                message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ModelGeneration.Failure(
                    response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound
                        ? "provider_unavailable"
                        : "provider_error",
                    "Ollama generation request failed.",
                    response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.RequestTimeout);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var lineReader = new BoundedLineReader(stream, checked(request.MaxOutputBytes * 6 + 1_024));
            while (true)
            {
                var lineBytes = await lineReader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (lineBytes is null)
                {
                    break;
                }

                var line = new UTF8Encoding(false, true).GetString(lineBytes);
                using var chunk = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
                var root = chunk.RootElement;
                if (root.TryGetProperty("error", out _))
                {
                    return ModelGeneration.Failure("provider_error", "Ollama returned a generation error.");
                }

                if (root.TryGetProperty("response", out var responseText))
                {
                    if (responseText.ValueKind != JsonValueKind.String)
                    {
                        return ModelGeneration.Failure("provider_error", "Ollama response had an invalid shape.");
                    }

                    var bytes = Encoding.UTF8.GetBytes(responseText.GetString()!);
                    if (output.Length + bytes.Length > request.MaxOutputBytes)
                    {
                        return ModelGeneration.Failure("model_output_invalid", "Model output exceeded the UTF-8 byte limit.");
                    }

                    await output.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
                }

                if (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
                {
                    break;
                }
            }

            var content = new UTF8Encoding(false, true).GetString(output.ToArray());
            return string.IsNullOrWhiteSpace(content)
                ? ModelGeneration.Failure("model_output_invalid", "Ollama returned empty output.")
                : ModelGeneration.Success(content);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ModelGeneration.Failure("provider_timeout", "Ollama generation timed out.", true);
        }
        catch (HttpRequestException)
        {
            return ModelGeneration.Failure("provider_unavailable", "Ollama is unavailable.", true);
        }
        catch (JsonException)
        {
            return ModelGeneration.Failure("provider_error", "Ollama returned malformed generation data.");
        }
        catch (InvalidDataException)
        {
            return ModelGeneration.Failure("model_output_invalid", "Ollama output exceeded a configured stream bound.");
        }
        catch (DecoderFallbackException)
        {
            return ModelGeneration.Failure("provider_error", "Ollama returned invalid UTF-8 data.");
        }
    }

    private static int StrictByteCount(string text) => new UTF8Encoding(false, true).GetByteCount(text);

    private sealed class BoundedLineReader(Stream stream, int maximumLineBytes)
    {
        private readonly byte[] _buffer = new byte[1_024];
        private int _offset;
        private int _count;

        public async Task<byte[]?> ReadLineAsync(CancellationToken cancellationToken)
        {
            using var line = new MemoryStream();
            while (true)
            {
                if (_offset == _count)
                {
                    _count = await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
                    _offset = 0;
                    if (_count == 0)
                    {
                        return line.Length == 0 ? null : line.ToArray();
                    }
                }

                var start = _offset;
                while (_offset < _count && _buffer[_offset] != (byte)'\n')
                {
                    _offset++;
                }

                var length = _offset - start;
                if (line.Length + length > maximumLineBytes)
                {
                    throw new InvalidDataException("Ollama stream line exceeded the configured bound.");
                }

                line.Write(_buffer, start, length);
                if (_offset < _count && _buffer[_offset] == (byte)'\n')
                {
                    _offset++;
                    var bytes = line.ToArray();
                    if (bytes.Length > 0 && bytes[^1] == (byte)'\r')
                    {
                        Array.Resize(ref bytes, bytes.Length - 1);
                    }

                    return bytes;
                }
            }
        }
    }
}
