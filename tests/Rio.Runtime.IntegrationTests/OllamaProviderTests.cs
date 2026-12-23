using System.Net;
using System.Text;
using System.Text.Json;
using Rio.Contracts;
using Rio.Providers.Ollama;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class OllamaProviderTests
{
    [Fact]
    public async Task DisabledProviderDoesNotMakeHttpRequests()
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("HTTP must not be used."));
        var provider = Create(handler, enabled: false);
        var health = await provider.GetHealthAsync(CancellationToken.None);
        var result = await provider.GenerateAsync(Request(), CancellationToken.None);
        Assert.Equal(ModelProviderHealth.Disabled, health.State);
        Assert.Equal("provider_unavailable", result.Error?.Code);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task UnsuccessfulHealthEndpointIsReportedUnavailable()
    {
        var provider = Create(new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))), enabled: true);
        var health = await provider.GetHealthAsync(CancellationToken.None);
        Assert.Equal(ModelProviderHealth.Unavailable, health.State);
    }

    [Fact]
    public async Task GenerationParsesFakeStreamingResponse()
    {
        var provider = Create(new RecordingHandler((_, _) => Task.FromResult(Response(
            """{"response":"{\"schemaVersion\":1,\"kind\":\"clarification\",\"summary\":\"Need detail\",\"questions\":[\"Which?\"]}","done":true}""" + "\n"))), true);
        var result = await provider.GenerateAsync(Request(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Contains("\"kind\":\"clarification\"", result.Content);
    }

    [Fact]
    public async Task StructuredRequestDisablesThinkingAndBoundsPlanningOutput()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(Response(
            """{"response":"{\"schemaVersion\":1,\"kind\":\"clarification\",\"summary\":\"Need detail\",\"questions\":[\"Which?\"]}","done":true}""" + "\n")));
        var provider = Create(handler, true);

        var result = await provider.GenerateAsync(Request(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        using var body = JsonDocument.Parse(handler.RequestBodies.Single());
        var root = body.RootElement;
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.Equal("json", root.GetProperty("format").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());

        var requestOptions = root.GetProperty("options");
        Assert.Equal(4_096, requestOptions.GetProperty("num_ctx").GetInt32());
        var numPredict = requestOptions.GetProperty("num_predict").GetInt32();
        Assert.Equal(1_024, numPredict);
        Assert.InRange(numPredict, 256, 1_024);
        Assert.Equal(0, requestOptions.GetProperty("temperature").GetInt32());
    }

    [Fact]
    public async Task StructuredRequestStillDistinguishesTimeoutFromCallerCancellation()
    {
        var timeoutHandler = new RecordingHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response(string.Empty);
        });
        var timeoutProvider = Create(timeoutHandler, true);
        var timedOut = await timeoutProvider.GenerateAsync(
            Request(DateTimeOffset.UtcNow.AddMilliseconds(50)), CancellationToken.None);
        Assert.Equal("provider_timeout", timedOut.Error?.Code);

        var cancellationHandler = new RecordingHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response(string.Empty);
        });
        var provider = Create(cancellationHandler, true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GenerateAsync(Request(), cancellation.Token));
    }

    [Fact]
    public async Task MalformedProviderChunkIsTypedError()
    {
        var provider = Create(new RecordingHandler((_, _) => Task.FromResult(Response("{bad json}\n"))), true);
        var result = await provider.GenerateAsync(Request(), CancellationToken.None);
        Assert.Equal("provider_error", result.Error?.Code);
    }

    [Fact]
    public async Task OutputOverflowIsRejectedWhileReading()
    {
        var huge = new string('x', 8_300);
        var provider = Create(new RecordingHandler((_, _) => Task.FromResult(Response(
            System.Text.Json.JsonSerializer.Serialize(new { response = huge, done = true }) + "\n"))), true);
        var result = await provider.GenerateAsync(Request(), CancellationToken.None);
        Assert.Equal("model_output_invalid", result.Error?.Code);
    }

    [Fact]
    public async Task DeadlineTimeoutIsDistinctFromCallerCancellation()
    {
        var handler = new RecordingHandler(async (_, request) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, request);
            return Response(string.Empty);
        });
        var provider = Create(handler, true);
        var result = await provider.GenerateAsync(Request(DateTimeOffset.UtcNow.AddMilliseconds(30)), CancellationToken.None);
        Assert.Equal("provider_timeout", result.Error?.Code);
    }

    [Fact]
    public async Task CallerCancellationPropagatesToHttpRequest()
    {
        var handler = new RecordingHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response(string.Empty);
        });
        var provider = Create(handler, true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GenerateAsync(Request(), cancellation.Token));
    }

    [Fact]
    public async Task ProviderHttpFailureIsNotReportedAsModelOutput()
    {
        var provider = Create(new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))), true);
        var result = await provider.GenerateAsync(Request(), CancellationToken.None);
        Assert.Equal("provider_unavailable", result.Error?.Code);
    }

    private static OllamaModelProvider Create(RecordingHandler handler, bool enabled)
    {
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:11434/"), Timeout = Timeout.InfiniteTimeSpan };
        return new OllamaModelProvider(client, new OllamaOptions { Enabled = enabled });
    }

    private static ModelRequest Request(DateTimeOffset? deadline = null) =>
        new("request", "qwen3.5:4b", [new ModelMessage("user", "hello", "untrusted")],
            "schema", 8_192, deadline ?? DateTimeOffset.UtcNow.AddSeconds(2));

    private static HttpResponseMessage Response(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/x-ndjson") };

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => _requestCount;
        public List<string> RequestBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            if (request.Content is not null)
            {
                RequestBodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            return await responder(request, cancellationToken);
        }
    }
}
