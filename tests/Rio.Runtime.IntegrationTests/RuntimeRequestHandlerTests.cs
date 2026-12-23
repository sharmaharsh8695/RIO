using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class RuntimeRequestHandlerTests
{
    [Fact]
    public async Task FourOperationsUseDurableRepositoryAndProviderIsNotInvokedForHealth()
    {
        var (database, repository, path) = await CreateRepositoryAsync();
        try
        {
            var provider = new CountingProvider();
            var handler = new RuntimeRequestHandler(repository, provider, NullLogger<RuntimeRequestHandler>.Instance);
            var health = await handler.HandleAsync(Request(Protocol.Health, new { }), CancellationToken.None);
            Assert.Equal("ok", health.Status);
            Assert.Equal("not_checked", health.Result?.GetProperty("modelProvider").GetString());
            Assert.Equal(Protocol.Version, health.Result?.GetProperty("protocolVersion").GetInt32());
            Assert.Equal(
                Protocol.SupportedOperations.ToArray(),
                health.Result?.GetProperty("supportedOperations").EnumerateArray()
                    .Select(item => item.GetString()).OfType<string>().ToArray());
            Assert.Equal(0, provider.GenerateCalls);

            var submission = await handler.HandleAsync(
                Request(Protocol.SubmitText, new SubmitTextRequest("same-id", "some text")), CancellationToken.None);
            var taskId = submission.Result!.Value.GetProperty("taskId").GetString()!;
            var repeated = await handler.HandleAsync(
                Request(Protocol.SubmitText, new SubmitTextRequest("same-id", "some text")), CancellationToken.None);
            Assert.Equal(taskId, repeated.Result!.Value.GetProperty("taskId").GetString());

            var get = await handler.HandleAsync(Request(Protocol.GetTask, new GetTaskRequest(taskId)), CancellationToken.None);
            Assert.Equal("queued", get.Result!.Value.GetProperty("taskState").GetString());

            var cancel = await handler.HandleAsync(Request(Protocol.CancelTask, new CancelTaskRequest(taskId)), CancellationToken.None);
            Assert.Equal("requested", cancel.Result!.Value.GetProperty("cancellation").GetString());
            var final = await repository.GetTaskAsync(taskId, CancellationToken.None);
            Assert.Equal(TaskState.Canceled, final?.State);
        }
        finally
        {
            DeleteTestDirectory(path);
        }
    }

    [Fact]
    public async Task UnknownOperationAndUnknownPayloadFieldsAreRejected()
    {
        var (database, repository, path) = await CreateRepositoryAsync();
        try
        {
            var handler = new RuntimeRequestHandler(repository, new CountingProvider(),
                NullLogger<RuntimeRequestHandler>.Instance);
            var unknownOperation = await handler.HandleAsync(
                Request("execute", new { }), CancellationToken.None);
            Assert.Equal("invalid_request", unknownOperation.Error?.Code);

            var unknownField = await handler.HandleAsync(
                Request(Protocol.GetTask, new { taskId = Guid.NewGuid().ToString("N"), extra = "not allowed" }),
                CancellationToken.None);
            Assert.Equal("invalid_request", unknownField.Error?.Code);
        }
        finally
        {
            DeleteTestDirectory(path);
        }
    }

    [Fact]
    public async Task UnavailableProviderDegradesHealthWithoutInference()
    {
        var (database, repository, path) = await CreateRepositoryAsync();
        try
        {
            var provider = new CountingProvider(ModelProviderHealth.Unavailable);
            var handler = new RuntimeRequestHandler(repository, provider, NullLogger<RuntimeRequestHandler>.Instance);
            var health = await handler.HandleAsync(Request(Protocol.Health, new { }), CancellationToken.None);
            Assert.Equal("degraded", health.Result?.GetProperty("state").GetString());
            Assert.Equal("unavailable", health.Result?.GetProperty("modelProvider").GetString());
            Assert.Equal(0, provider.GenerateCalls);
        }
        finally
        {
            DeleteTestDirectory(path);
        }
    }

    [Fact]
    public async Task ChangedSubmissionPayloadIsRejected()
    {
        var (database, repository, path) = await CreateRepositoryAsync();
        try
        {
            var handler = new RuntimeRequestHandler(repository, new CountingProvider(),
                NullLogger<RuntimeRequestHandler>.Instance);
            await handler.HandleAsync(Request(Protocol.SubmitText,
                new SubmitTextRequest("same-id", "first text")), CancellationToken.None);
            var changed = await handler.HandleAsync(Request(Protocol.SubmitText,
                new SubmitTextRequest("same-id", "second text")), CancellationToken.None);
            Assert.Equal("request_not_idempotent", changed.Error?.Code);
        }
        finally
        {
            DeleteTestDirectory(path);
        }
    }

    [Fact]
    public async Task ErrorLogsAndClientErrorsDoNotRevealRequestOrExceptionText()
    {
        const string marker = "SECRET-MARKER-NOT-FOR-LOGS";
        var logger = new CapturingLogger();
        var handler = new RuntimeRequestHandler(new ThrowingRepository(marker), new CountingProvider(), logger);
        var response = await handler.HandleAsync(
            Request(Protocol.SubmitText, new SubmitTextRequest("redaction-id", marker)),
            CancellationToken.None);

        Assert.Equal("storage_error", response.Error?.Code);
        Assert.DoesNotContain(marker, response.Error?.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.All(logger.Messages, message => Assert.DoesNotContain(marker, message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("password = \"correct-horse-battery\"")]
    [InlineData("api_key: sk-abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("AWS access key AKIA1234567890ABCDEF")]
    [InlineData("aws_secret_access_key = \"abcd1234secret\"")]
    [InlineData("AccountKey=abcd1234secret")]
    [InlineData("token=ghp_abcdefghijklmnopqrstuvwxyz123456")]
    public async Task CredentialLikeSubmissionIsRejectedBeforePersistenceWithoutEcho(string suspicious)
    {
        var (database, repository, path) = await CreateRepositoryAsync();
        try
        {
            var handler = new RuntimeRequestHandler(repository, new CountingProvider(),
                NullLogger<RuntimeRequestHandler>.Instance);
            var rejected = await handler.HandleAsync(Request(Protocol.SubmitText,
                new SubmitTextRequest("credential-key", suspicious)), CancellationToken.None);

            Assert.Equal("credential_like_input", rejected.Error?.Code);
            Assert.DoesNotContain(suspicious, rejected.Error?.Message ?? string.Empty, StringComparison.Ordinal);

            // The rejected key was never reserved: a clean request can use it.
            var accepted = await handler.HandleAsync(Request(Protocol.SubmitText,
                new SubmitTextRequest("credential-key", "Please help me plan a garden.")), CancellationToken.None);
            Assert.Equal("ok", accepted.Status);
        }
        finally
        {
            DeleteTestDirectory(path);
        }
    }

    [Theory]
    [InlineData("Explain how bearer authentication works conceptually.")]
    [InlineData("My password manager has a useful search feature.")]
    [InlineData("Set the API key field in the documentation example to an empty value.")]
    [InlineData("The AWS access key format is documented publicly.")]
    public void CredentialDetectorAllowsOrdinaryCredentialRelatedDiscussion(string ordinaryText) =>
        Assert.False(CredentialInputDetector.ContainsCredentialLikeContent(ordinaryText));

    private static IpcRequestEnvelope Request<T>(string operation, T payload) =>
        new(Protocol.Version, Guid.NewGuid().ToString("N"), operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options), DateTimeOffset.UtcNow.AddSeconds(5));

    private static async Task<(SqliteDatabase Database, SqliteTaskRepository Repository, string Path)> CreateRepositoryAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rio-handler-{Guid.NewGuid():N}", "state.db");
        var database = new SqliteDatabase(path);
        await database.InitializeAsync(CancellationToken.None);
        return (database, new SqliteTaskRepository(database), path);
    }

    private static void DeleteTestDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class CountingProvider(ModelProviderHealth healthState = ModelProviderHealth.Disabled) : IModelProvider
    {
        public int GenerateCalls { get; private set; }
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(healthState));
        public Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            GenerateCalls++;
            return Task.FromResult(ModelGeneration.Failure("provider_unavailable", "Disabled."));
        }
    }

    private sealed class ThrowingRepository(string message) : ITaskRepository
    {
        public Task<CreateSubmissionResult> CreateSubmissionAsync(string clientSubmissionId, string inputText, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(message);
        public Task<TaskDocument?> GetTaskAsync(string taskId, CancellationToken cancellationToken) =>
            Task.FromResult<TaskDocument?>(null);
        public Task<TaskDocument?> TryClaimNextQueuedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<TaskDocument?>(null);
        public Task<TaskDocument?> RequestCancellationAsync(string taskId, CancellationToken cancellationToken) =>
            Task.FromResult<TaskDocument?>(null);
        public Task<TaskDocument> CompleteAsync(string taskId, TaskState terminalState, JsonElement? result, IpcError? error, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
        public Task RecoverAfterUncleanShutdownAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CapturingLogger : ILogger<RuntimeRequestHandler>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
