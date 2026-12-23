using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Rio.Contracts;
using Rio.Core;
using Rio.Memory;
using Rio.Persistence;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class MemoryIpcTests
{
    [Fact]
    public async Task MemoryDisabledByDefaultIsNotAdvertisedOrAccepted()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: false);
        var health = await fixture.Handler.HandleAsync(Request(2, Protocol.Health, new { }),
            CancellationToken.None);

        Assert.Equal("ok", health.Status);
        Assert.Equal(2, health.ProtocolVersion);
        Assert.DoesNotContain("memory-list", Operations(health));
        Assert.Equal(Protocol.SupportedOperations, Operations(health));

        var rejected = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryList,
            new { scopeId = "user-1" }), CancellationToken.None);
        Assert.Equal("error", rejected.Status);
        Assert.Equal(Protocol.FeatureDisabled, rejected.Error?.Code);
        Assert.Equal(2, rejected.ProtocolVersion);
    }

    [Fact]
    public async Task V1RequestsKeepV1BehaviourAndNeverSeeMemoryOperations()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        var health = await fixture.Handler.HandleAsync(Request(1, Protocol.Health, new { }),
            CancellationToken.None);
        Assert.Equal("ok", health.Status);
        Assert.Equal(1, health.ProtocolVersion);
        Assert.Equal(new[] { "health", "submit-text", "get-task", "cancel-task" }, Operations(health));

        var memory = await fixture.Handler.HandleAsync(Request(1, Protocol.MemoryList,
            new { scopeId = "user-1" }), CancellationToken.None);
        Assert.Equal(Protocol.UnknownOperation, memory.Error?.Code);
        Assert.Equal(1, memory.ProtocolVersion);

        var submitted = await fixture.Handler.HandleAsync(Request(1, Protocol.SubmitText,
            new SubmitTextRequest("v1-client", "hello from a v1 client")), CancellationToken.None);
        Assert.Equal("ok", submitted.Status);
        Assert.Equal(1, submitted.ProtocolVersion);
        var taskId = submitted.Result!.Value.GetProperty("taskId").GetString()!;

        var fetched = await fixture.Handler.HandleAsync(Request(1, Protocol.GetTask,
            new GetTaskRequest(taskId)), CancellationToken.None);
        Assert.Equal("queued", fetched.Result!.Value.GetProperty("taskState").GetString());
        Assert.Equal(1, fetched.ProtocolVersion);
    }

    [Fact]
    public async Task V2HealthAdvertisesMemoryOperationsOnlyWhenEnabled()
    {
        await using var enabled = await Fixture.CreateAsync(enabled: true);
        var health = await enabled.Handler.HandleAsync(Request(2, Protocol.Health, new { }),
            CancellationToken.None);
        Assert.Equal(2, health.ProtocolVersion);
        Assert.Equal(
            new[]
            {
                "health", "submit-text", "get-task", "cancel-task", "memory-list", "memory-get",
                "memory-update", "memory-confirm", "memory-delete", "memory-export"
            },
            Operations(health));
    }

    [Fact]
    public async Task MemoryCrudRoundTripThroughIpc()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "The user lives in Paris"),
            CancellationToken.None);

        var list = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryList,
            new MemoryListRequest("user-1")), CancellationToken.None);
        Assert.Equal("ok", list.Status);
        var listed = Assert.Single(list.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(item.MemoryId, listed.GetProperty("memoryId").GetString());
        Assert.Equal("confirmed_user_fact", listed.GetProperty("epistemicClass").GetString());
        Assert.False(listed.TryGetProperty("content", out _));

        var get = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryGet,
            new MemoryGetRequest("user-1", item.MemoryId)), CancellationToken.None);
        Assert.Equal("ok", get.Status);
        Assert.Equal("The user lives in Paris", get.Result!.Value.GetProperty("content").GetString());
        Assert.Equal(item.ContentHash, get.Result!.Value.GetProperty("contentHash").GetString());
        Assert.Single(get.Result!.Value.GetProperty("evidence").EnumerateArray());

        var updated = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryUpdate,
            new MemoryUpdateRequest("user-1", item.MemoryId, item.ContentHash,
                "The user lives in Lyon", "user_correction")), CancellationToken.None);
        Assert.Equal("ok", updated.Status);
        var correctedId = updated.Result!.Value.GetProperty("memoryId").GetString()!;
        Assert.NotEqual(item.MemoryId, correctedId);
        Assert.Equal(item.MemoryId, updated.Result!.Value.GetProperty("supersedesMemoryId").GetString());
        Assert.Equal("The user lives in Lyon", updated.Result!.Value.GetProperty("content").GetString());

        var previous = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryGet,
            new MemoryGetRequest("user-1", item.MemoryId)), CancellationToken.None);
        Assert.Equal("superseded", previous.Result!.Value.GetProperty("status").GetString());

        var deleted = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryDelete,
            new MemoryDeleteRequest("user-1", correctedId, "ipc-delete-1", "soft", "user_request")),
            CancellationToken.None);
        Assert.Equal("ok", deleted.Status);
        Assert.False(deleted.Result!.Value.GetProperty("alreadyDeleted").GetBoolean());

        var repeated = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryDelete,
            new MemoryDeleteRequest("user-1", correctedId, "ipc-delete-1", "soft", "user_request")),
            CancellationToken.None);
        Assert.True(repeated.Result!.Value.GetProperty("alreadyDeleted").GetBoolean());

        var gone = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryGet,
            new MemoryGetRequest("user-1", correctedId)), CancellationToken.None);
        Assert.Equal(Protocol.NotFound, gone.Error?.Code);
        Assert.Null(gone.Result);
    }

    [Fact]
    public async Task StaleUpdateAndUnknownMemoryReturnTypedErrors()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "The user lives in Paris"),
            CancellationToken.None);

        var stale = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryUpdate,
            new MemoryUpdateRequest("user-1", item.MemoryId, "stale-token", "Changed", "user_correction")),
            CancellationToken.None);
        Assert.Equal(Protocol.Conflict, stale.Error?.Code);

        var missing = Guid.NewGuid().ToString("N");
        var get = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryGet,
            new MemoryGetRequest("user-1", missing)), CancellationToken.None);
        Assert.Equal(Protocol.NotFound, get.Error?.Code);

        var confirm = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryConfirm,
            new MemoryConfirmRequest("user-1", missing, "confirmed_user_fact", "owner:1")),
            CancellationToken.None);
        Assert.Equal(Protocol.NotFound, confirm.Error?.Code);

        var delete = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryDelete,
            new MemoryDeleteRequest("user-1", missing, "missing-delete", "soft", "user_request")),
            CancellationToken.None);
        Assert.Equal(Protocol.NotFound, delete.Error?.Code);
    }

    [Fact]
    public async Task MemoryPayloadsAreValidatedStrictly()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "The user lives in Paris"),
            CancellationToken.None);

        var unknownField = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryList,
            new { scopeId = "user-1", unexpected = true }), CancellationToken.None);
        Assert.Equal("invalid_request", unknownField.Error?.Code);

        var missingField = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryList,
            new { }), CancellationToken.None);
        Assert.Equal("invalid_request", missingField.Error?.Code);

        var badMode = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryDelete,
            new MemoryDeleteRequest("user-1", item.MemoryId, "bad-mode-op", "purge", "user_request")),
            CancellationToken.None);
        Assert.Equal("invalid_request", badMode.Error?.Code);

        var badClass = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryConfirm,
            new MemoryConfirmRequest("user-1", item.MemoryId, "ConfirmUserFact", "owner:1")),
            CancellationToken.None);
        Assert.Equal("invalid_request", badClass.Error?.Code);

        var badExportFormat = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryExport,
            new MemoryExportIpcRequest("user-1", "export.xml", "xml")), CancellationToken.None);
        Assert.Equal("invalid_request", badExportFormat.Error?.Code);

        var credentialLike = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryUpdate,
            new MemoryUpdateRequest("user-1", item.MemoryId, item.ContentHash,
                "password = \"correct-horse-battery\"", "user_correction")), CancellationToken.None);
        Assert.Equal("invalid_request", credentialLike.Error?.Code);
        Assert.DoesNotContain("correct-horse-battery",
            credentialLike.Error?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MemoryExportWritesAFileAndRefusesOverwrite()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.EnsureScopeAsync();
        await fixture.Store.AddAsync(Fact("user-1", "Export marker"), CancellationToken.None);

        var exported = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryExport,
            new MemoryExportIpcRequest("user-1", "ipc-export.json")), CancellationToken.None);
        Assert.Equal("ok", exported.Status);
        Assert.Equal("ipc-export.json", exported.Result!.Value.GetProperty("fileName").GetString());
        Assert.Equal(1, exported.Result!.Value.GetProperty("itemCount").GetInt32());
        Assert.True(File.Exists(Path.Combine(fixture.ExportRoot, "ipc-export.json")));

        var repeated = await fixture.Handler.HandleAsync(Request(2, Protocol.MemoryExport,
            new MemoryExportIpcRequest("user-1", "ipc-export.json")), CancellationToken.None);
        Assert.Equal(Protocol.Conflict, repeated.Error?.Code);
        Assert.Contains("already exists", repeated.Error?.Message ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);
    }

    private static string[] Operations(IpcResponseEnvelope response) =>
        response.Result!.Value.GetProperty("supportedOperations").EnumerateArray()
            .Select(item => item.GetString()).OfType<string>().ToArray();

    private static IpcRequestEnvelope Request<T>(int version, string operation, T payload) =>
        new(version, Guid.NewGuid().ToString("N"), operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options),
            DateTimeOffset.UtcNow.AddSeconds(10));

    private static MemoryDraft Fact(string scopeId, string content) => new()
    {
        ScopeId = scopeId,
        Category = MemoryCategory.Semantic,
        Subject = "user.location",
        Predicate = "lives_in",
        Content = content,
        Importance = 80,
        Confidence = 95,
        EpistemicClass = EpistemicClass.ConfirmedUserFact,
        SourceKind = MemorySourceKind.UserExplicit,
        SourceRef = "conversation:1",
        SourceTrust = MemorySourceTrust.TrustedUser,
        ExtractionMethod = MemoryExtractionMethod.UserCreated,
        RetentionClass = RetentionClass.Standard
    };

    private sealed class DisabledProvider : IModelProvider
    {
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

        public Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ModelGeneration.Failure("provider_disabled", "Disabled in tests."));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(string directory, string exportRoot, SqliteMemoryStore store,
            RuntimeRequestHandler handler)
        {
            Directory = directory;
            ExportRoot = exportRoot;
            Store = store;
            Handler = handler;
        }

        public string Directory { get; }

        public string ExportRoot { get; }

        public SqliteMemoryStore Store { get; }

        public RuntimeRequestHandler Handler { get; }

        public static async Task<Fixture> CreateAsync(bool enabled)
        {
            var directory = Path.Combine(Path.GetTempPath(), $"rio-memory-ipc-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var exportRoot = Path.Combine(directory, "exports");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var options = new MemoryOptions { Enabled = enabled, ExportRoot = exportRoot };
            var store = new SqliteMemoryStore(database,
                new FixedClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)),
                new IncrementingIdGenerator("mem"), options);
            var handler = new RuntimeRequestHandler(new SqliteTaskRepository(database),
                new DisabledProvider(), NullLogger<RuntimeRequestHandler>.Instance, store, options);
            return new Fixture(directory, exportRoot, store, handler);
        }

        public Task EnsureScopeAsync() =>
            Store.EnsureScopeAsync(MemoryScopeKind.User, "user-1", null, null, CancellationToken.None);

        public ValueTask DisposeAsync()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }
}
