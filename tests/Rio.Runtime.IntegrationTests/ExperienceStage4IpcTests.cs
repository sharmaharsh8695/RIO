using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Rio.Contracts;
using Rio.Core;
using Rio.Experience;
using Rio.Memory;
using Rio.Persistence;
using Rio.Runtime;
using Rio.Transport.NamedPipes;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class ExperienceStage4IpcTests
{
    private const string ScopeId = "local-user";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable()
    {
        await using var disabled = await Fixture.CreateAsync(enabled: false);
        var disabledHealth = await disabled.Handler.HandleAsync(
            Request(Protocol.Health, new { }), CancellationToken.None);
        AssertSuccess(disabledHealth);
        Assert.Equal(2, disabledHealth.ProtocolVersion);
        Assert.Equal(Protocol.SupportedOperations, Operations(disabledHealth.Result!.Value));

        foreach (var operation in Protocol.ExperienceOperations)
        {
            var rejected = await disabled.Handler.HandleAsync(
                Request(operation, new { scopeId = ScopeId }), CancellationToken.None);
            AssertError(rejected, Protocol.FeatureDisabled);
            Assert.Equal(2, rejected.ProtocolVersion);
        }

        await using var enabled = await Fixture.CreateAsync(enabled: true);
        await enabled.InitializeScopeAsync();

        var v1Health = await enabled.Handler.HandleAsync(
            Request(Protocol.Health, new { }, Protocol.MinSupportedVersion), CancellationToken.None);
        AssertSuccess(v1Health);
        Assert.Equal(1, v1Health.ProtocolVersion);
        Assert.Equal(new[] { "health", "submit-text", "get-task", "cancel-task" },
            Operations(v1Health.Result!.Value));

        foreach (var operation in Protocol.ExperienceOperations)
        {
            var v1Rejected = await enabled.Handler.HandleAsync(
                Request(operation, new { scopeId = ScopeId }, Protocol.MinSupportedVersion),
                CancellationToken.None);
            AssertError(v1Rejected, Protocol.UnknownOperation, Protocol.MinSupportedVersion);
            Assert.Equal(1, v1Rejected.ProtocolVersion);
        }

        var submitted = await enabled.Handler.HandleAsync(
            Request(Protocol.SubmitText,
                new SubmitTextRequest("v1-stage4-client", "V1_STAGE4_TEXT"),
                Protocol.MinSupportedVersion), CancellationToken.None);
        AssertSuccess(submitted);
        Assert.Equal(1, submitted.ProtocolVersion);
        var taskId = submitted.Result!.Value.GetProperty("taskId").GetString()!;
        var fetched = await enabled.Handler.HandleAsync(
            Request(Protocol.GetTask, new GetTaskRequest(taskId), Protocol.MinSupportedVersion),
            CancellationToken.None);
        AssertSuccess(fetched);
        Assert.Equal(1, fetched.ProtocolVersion);
        Assert.Equal("queued", fetched.Result!.Value.GetProperty("taskState").GetString());

        var v2Health = await enabled.Handler.HandleAsync(
            Request(Protocol.Health, new { }), CancellationToken.None);
        AssertSuccess(v2Health);
        Assert.Equal(2, v2Health.ProtocolVersion);
        Assert.Equal(
            Protocol.SupportedOperations.Concat(Protocol.ExperienceOperations).ToArray(),
            Operations(v2Health.Result!.Value));

        Assert.Equal(
            new[] { "health", "submit-text", "get-task", "cancel-task" },
            Protocol.GetSupportedOperations(1, memoryEnabled: true, experienceEnabled: true));
        Assert.Equal(
            new[] { "health", "submit-text", "get-task", "cancel-task" },
            Protocol.GetSupportedOperations(2, memoryEnabled: false, experienceEnabled: false));
        Assert.Equal(
            new[] { "health", "submit-text", "get-task", "cancel-task" },
            Protocol.GetSupportedOperations(2, memoryEnabled: true, experienceEnabled: false)
                .Take(4));
        Assert.Equal(
            Protocol.ExperienceOperations,
            Protocol.GetSupportedOperations(2, memoryEnabled: false, experienceEnabled: true)
                .Skip(4));

        Assert.Throws<ExperienceValidationException>(() =>
            new ExperienceRuntimeOptions { Enabled = true, ScopeId = string.Empty }.Validate());
        Assert.Throws<ExperienceValidationException>(() =>
            new ExperienceRuntimeOptions { Enabled = true, ScopeId = "bad\nscope" }.Validate());
        new ExperienceRuntimeOptions { Enabled = false, ScopeId = string.Empty }.Validate();
    }

    [Fact]
    public async Task ScopeMismatchIsDeniedBeforeAnyStoreAccess()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        var probe = new ProbeExperienceStore(fixture.Store);
        var handler = fixture.CreateHandler(probe);

        var requests = new IpcRequestEnvelope[]
        {
            Request(Protocol.ExperienceList, new ExperienceListRequest("other-scope")),
            Request(Protocol.ExperienceGet, new ExperienceGetRequest("other-scope", "exp-1", "overview")),
            Request(Protocol.ExperienceDelete,
                new ExperienceDeleteRequest("other-scope", "exp-1", "op-1", "user_request")),
            Request(Protocol.FollowUpList, new FollowUpListRequest("other-scope")),
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                "other-scope", "fu-1", "op-1", new string('0', 64), "edit",
                "Text.", null, "normal", "open")),
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                "other-scope", "exp-1", "op-1", new string('0', 64), "user_correction",
                "Execution.", null, null))
        };

        foreach (var request in requests)
        {
            var response = await handler.HandleAsync(request, CancellationToken.None);
            AssertError(response, Protocol.ScopeDenied);
            Assert.DoesNotContain("other-scope", response.Error!.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("exp-1", response.Error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, probe.Calls);

        var malformedScope = await handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest("bad\nscope")),
            CancellationToken.None);
        AssertError(malformedScope, "invalid_request");
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task StrictPayloadValidationRejectsMalformedAndUnauthorizedFields()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        var hash = new string('a', 64);

        // Unknown fields, including client authority/identity fields, are rejected per operation.
        var unknownFieldPayloads = new (string Operation, object Payload)[]
        {
            (Protocol.ExperienceList, new { scopeId = ScopeId, actor = "admin" }),
            (Protocol.ExperienceGet,
                new { scopeId = ScopeId, experienceId = "exp-1", section = "overview", role = "owner" }),
            (Protocol.ExperienceDelete,
                new { scopeId = ScopeId, experienceId = "exp-1", operationId = "op-1",
                    reasonCode = "user_request", approved = true }),
            (Protocol.FollowUpList, new { scopeId = ScopeId, trust = "trusted" }),
            (Protocol.FollowUpUpdate,
                new { scopeId = ScopeId, followUpId = "fu-1", operationId = "op-1",
                    expectedVersion = hash, reasonCode = "edit", text = "Text.", dueUtc = (object?)null,
                    priority = "normal", state = "open", decidedBy = "owner" }),
            (Protocol.FollowUpUpdate,
                new { scopeId = ScopeId, followUpId = "fu-1", operationId = "op-1",
                    expectedVersion = hash, reasonCode = "edit", text = "Text.", dueUtc = (object?)null,
                    priority = "normal", state = "open", experienceId = "exp-1" }),
            (Protocol.ExperienceCorrect,
                new { scopeId = ScopeId, experienceId = "exp-1", operationId = "op-1",
                    expectedContentHash = hash, reasonCode = "user_correction",
                    executionSummary = "Execution.", outcomeSummary = (object?)null,
                    decisionSummary = (object?)null, objective = "Rewrite" }),
            (Protocol.ExperienceCorrect,
                new { scopeId = ScopeId, experienceId = "exp-1", operationId = "op-1",
                    expectedContentHash = hash, reasonCode = "user_correction",
                    executionSummary = "Execution.", outcomeSummary = (object?)null,
                    decisionSummary = (object?)null, remarks = "note" })
        };
        foreach (var (operation, payload) in unknownFieldPayloads)
        {
            var response = await fixture.Handler.HandleAsync(
                Request(operation, payload), CancellationToken.None);
            AssertError(response, "invalid_request");
        }

        // Missing required fields, including required nullable keys for mutation DTOs.
        var missingPayloads = new (string Operation, string Json)[]
        {
            (Protocol.ExperienceList, """{}"""),
            (Protocol.ExperienceGet, $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1"}"""),
            (Protocol.ExperienceDelete,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1"}"""),
            (Protocol.FollowUpList, """{}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"Text.","priority":"normal","state":"open"}"""),
            (Protocol.ExperienceCorrect,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1","expectedContentHash":"{{hash}}","reasonCode":"user_correction","executionSummary":"Execution.","outcomeSummary":null}""")
        };
        foreach (var (operation, json) in missingPayloads)
        {
            var response = await fixture.Handler.HandleAsync(
                RawRequest(operation, json), CancellationToken.None);
            AssertError(response, "invalid_request");
        }

        // Duplicate keys and non-object payloads.
        foreach (var operation in Protocol.ExperienceOperations)
        {
            var duplicate = await fixture.Handler.HandleAsync(
                RawRequest(operation,
                    $$"""{"scopeId":"{{ScopeId}}","scopeId":"{{ScopeId}}"}"""),
                CancellationToken.None);
            AssertError(duplicate, "invalid_request");

            foreach (var nonObject in new[] { "[]", "\"text\"", "null", "17" })
            {
                var response = await fixture.Handler.HandleAsync(
                    RawRequest(operation, nonObject), CancellationToken.None);
                AssertError(response, "invalid_request");
            }
        }

        // Wrong types and invalid request values.
        var invalidPayloads = new (string Operation, string Json)[]
        {
            (Protocol.ExperienceList, $$"""{"scopeId":"{{ScopeId}}","limit":"ten"}"""),
            (Protocol.ExperienceList, $$"""{"scopeId":"{{ScopeId}}","limit":0}"""),
            (Protocol.ExperienceList, $$"""{"scopeId":"{{ScopeId}}","limit":201}"""),
            (Protocol.ExperienceList, $$"""{"scopeId":"{{ScopeId}}","outcome":"Succeeded"}"""),
            (Protocol.ExperienceList, $$"""{"scopeId":"{{ScopeId}}","outcome":"success"}"""),
            (Protocol.ExperienceList,
                $$"""{"scopeId":"{{ScopeId}}","createdFromUtc":"2026-12-03T00:00:00Z","createdToUtc":"2026-12-01T00:00:00Z"}"""),
            (Protocol.ExperienceList,
                $$"""{"scopeId":"{{ScopeId}}","createdFromUtc":"not-a-date"}"""),
            (Protocol.ExperienceList,
                $$"""{"scopeId":"{{ScopeId}}","entityId":""}"""),
            (Protocol.ExperienceList,
                $$"""{"scopeId":"{{ScopeId}}","continuationToken":"bad token!"}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"Overview"}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"children"}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"overview","limit":10}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"overview","continuationToken":"abcd"}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"objective","limit":10}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"summaries","continuationToken":"abcd"}"""),
            (Protocol.ExperienceGet,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","section":"decisions","limit":201}"""),
            (Protocol.ExperienceGet,
                RawJsonGetWithControlId()),
            (Protocol.ExperienceDelete,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"has space","reasonCode":"user_request"}"""),
            (Protocol.ExperienceDelete,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1","reasonCode":"User_Request"}"""),
            (Protocol.ExperienceDelete,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"{{new string('x', 129)}}","operationId":"op-1","reasonCode":"user_request"}"""),
            (Protocol.FollowUpList,
                $$"""{"scopeId":"{{ScopeId}}","state":"OPEN"}"""),
            (Protocol.FollowUpList,
                $$"""{"scopeId":"{{ScopeId}}","sourceKind":"User"}"""),
            (Protocol.FollowUpList,
                $$"""{"scopeId":"{{ScopeId}}","state":"unknown"}"""),
            (Protocol.FollowUpList,
                $$"""{"scopeId":"{{ScopeId}}","limit":201}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash.ToUpperInvariant()}}","reasonCode":"edit","text":"Text.","dueUtc":null,"priority":"normal","state":"open"}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"Text.","dueUtc":"not-a-date","priority":"normal","state":"open"}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"Text.","dueUtc":null,"priority":"normal","state":"Expired"}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"Text.","dueUtc":null,"priority":"normal","state":"unknown"}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"   ","dueUtc":null,"priority":"normal","state":"open"}"""),
            (Protocol.FollowUpUpdate,
                $$"""{"scopeId":"{{ScopeId}}","followUpId":"fu-1","operationId":"op-1","expectedVersion":"{{hash}}","reasonCode":"edit","text":"Text.","dueUtc":null,"priority":"normal","state":"open","decidedBy":"owner"}"""),
            (Protocol.ExperienceCorrect,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1","expectedContentHash":"short","reasonCode":"user_correction","executionSummary":"Execution.","outcomeSummary":null,"decisionSummary":null}"""),
            (Protocol.ExperienceCorrect,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1","expectedContentHash":"{{hash}}","reasonCode":"user_correction","executionSummary":"   ","outcomeSummary":null,"decisionSummary":null}"""),
            (Protocol.ExperienceCorrect,
                $$"""{"scopeId":"{{ScopeId}}","experienceId":"exp-1","operationId":"op-1","expectedContentHash":"{{hash}}","reasonCode":"user_correction","executionSummary":"Execution.","outcomeSummary":null,"decisionSummary":null,"outcome":"failed"}""")
        };
        foreach (var (operation, json) in invalidPayloads)
        {
            var response = await fixture.Handler.HandleAsync(
                RawRequest(operation, json), CancellationToken.None);
            AssertError(response, "invalid_request");
        }

        static string RawJsonGetWithControlId() =>
            $$"""{"scopeId":"{{ScopeId}}","experienceId":"bad\u0001id","section":"overview"}""";
    }

    [Fact]
    public async Task CredentialLikeInputIsRejectedWithoutEchoAuditOrStoredMutation()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        var experience = await fixture.RecordRichExperienceAsync("credential-task");
        var followUp = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = ScopeId,
                Text = "CREDENTIAL_FOLLOWUP_ORIGINAL",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        var dueVersion = ExperiencePolicy.ComputeFollowUpVersion(followUp);
        const string suspicious = "password = \"correct-horse-battery\"";

        var correction = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "credential-correct", experience.ContentHash,
                "user_correction", suspicious, null, null)), CancellationToken.None);
        AssertError(correction, Protocol.CredentialLikeInput);
        AssertSanitizedError(correction, suspicious, "correct-horse-battery", "password");

        var updateText = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, followUp.FollowUpId, "credential-update-text", dueVersion, "edit",
                suspicious, null, "normal", "open")), CancellationToken.None);
        AssertError(updateText, Protocol.CredentialLikeInput);
        AssertSanitizedError(updateText, suspicious, "correct-horse-battery", "password");

        var updatePriority = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, followUp.FollowUpId, "credential-update-priority", dueVersion, "edit",
                "Clean text.", null, suspicious, "open")), CancellationToken.None);
        AssertError(updatePriority, Protocol.CredentialLikeInput);
        AssertSanitizedError(updatePriority, suspicious, "correct-horse-battery", "password");

        var unchanged = await fixture.Store.GetAsync(experience.ExperienceId, ScopeId,
            CancellationToken.None);
        Assert.Equal(experience.ExecutionSummary, unchanged!.ExecutionSummary);
        Assert.Equal(experience.ContentHash, unchanged.ContentHash);
        var listed = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = ScopeId, ExperienceId = experience.ExperienceId },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        var unchangedFollowUp = Assert.Single(
            listed.Items, item => item.FollowUpId == followUp.FollowUpId);
        Assert.Equal("CREDENTIAL_FOLLOWUP_ORIGINAL", unchangedFollowUp.Text);
        Assert.Equal("normal", unchangedFollowUp.Priority);
        Assert.DoesNotContain(listed.Items,
            item => item.Text.Contains("password", StringComparison.OrdinalIgnoreCase)
                || item.Priority.Contains("password", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await fixture.AuditRowsAsync("experience.corrected"));
        Assert.Empty(await fixture.AuditRowsAsync("experience.correct_conflict"));
        Assert.Empty(await fixture.AuditRowsAsync("followup.updated"));
        Assert.Empty(await fixture.AuditRowsAsync("followup.update_conflict"));
        fixture.AssertLogsDoNotContain(suspicious, "correct-horse-battery");
    }

    [Fact]
    public async Task ExperienceListFiltersPaginatesAndProjectsWithoutLeakingChildren()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", ScopeId);
        await fixture.InsertEntityAsync("entity-b", "scope-b");

        var first = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "list-task-1",
            SessionId = "list-session-1",
            ScopeId = ScopeId,
            Objective = "LIST_ALPHA_MARKER",
            ExecutionSummary = "LIST_EXECUTION_SUMMARY_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 60,
            AttemptId = "list-attempt-1",
            StartedUtc = BaseTime.AddMinutes(-3),
            CompletedUtc = BaseTime.AddMinutes(-2),
            Decisions = [new DecisionDraft { Summary = "LIST_DECISION_MARKER" }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = ScopeId,
                    Text = "LIST_FOLLOWUP_MARKER",
                    Priority = "normal"
                }
            ],
            EntityIds = ["entity-a"]
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var second = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "list-task-2",
            ScopeId = ScopeId,
            Objective = "LIST_BETA_MARKER",
            Outcome = ExperienceOutcome.Failed,
            Importance = 50,
            AttemptId = "list-attempt-2"
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var third = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "list-task-3",
            ScopeId = ScopeId,
            Objective = "LIST_ALPHA_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 70,
            AttemptId = "list-attempt-3",
            EntityIds = ["entity-a"]
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var otherScope = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "list-task-other-scope",
            ScopeId = "scope-b",
            Objective = "LIST_CROSS_SCOPE_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "list-attempt-other-scope"
        });

        var response = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId)),
            CancellationToken.None);
        AssertSuccess(response);
        var result = response.Result!.Value;
        Assert.True(result.TryGetProperty("continuationToken", out var tokenElement));
        Assert.Equal(JsonValueKind.Null, tokenElement.ValueKind);
        var items = result.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([third.ExperienceId, second.ExperienceId, first.ExperienceId],
            items.Select(item => item.GetProperty("experienceId").GetString()!).ToArray());
        Assert.DoesNotContain(items, item =>
            item.GetProperty("scopeId").GetString() == "scope-b");

        var firstItem = items[2];
        Assert.Equal(
            new[]
            {
                "completedUtc", "contentHash", "createdUtc", "experienceId", "importance",
                "objective", "objectiveHash", "outcome", "scopeId", "sensitivity", "sessionId",
                "status", "taskId"
            },
            firstItem.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal("LIST_ALPHA_MARKER", firstItem.GetProperty("objective").GetString());
        Assert.Equal("succeeded", firstItem.GetProperty("outcome").GetString());
        Assert.Equal("active", firstItem.GetProperty("status").GetString());
        Assert.Equal("normal", firstItem.GetProperty("sensitivity").GetString());
        Assert.Equal("list-session-1", firstItem.GetProperty("sessionId").GetString());
        Assert.Equal(ExperiencePolicy.Format(BaseTime.AddMinutes(-2)),
            firstItem.GetProperty("completedUtc").GetString());
        Assert.DoesNotContain("LIST_EXECUTION_SUMMARY_MARKER",
            response.Result.Value.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("LIST_DECISION_MARKER",
            response.Result.Value.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("LIST_FOLLOWUP_MARKER",
            response.Result.Value.GetRawText(), StringComparison.Ordinal);

        var outcomeFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId, Outcome: "succeeded")),
            CancellationToken.None);
        AssertSuccess(outcomeFiltered);
        Assert.Equal([third.ExperienceId, first.ExperienceId],
            outcomeFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("experienceId").GetString()!).ToArray());

        var entityFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId, EntityId: "entity-a")),
            CancellationToken.None);
        AssertSuccess(entityFiltered);
        Assert.Equal([third.ExperienceId, first.ExperienceId],
            entityFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("experienceId").GetString()!).ToArray());

        var dateFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(
                ScopeId, CreatedFromUtc: second.CreatedUtc, CreatedToUtc: third.CreatedUtc)),
            CancellationToken.None);
        AssertSuccess(dateFiltered);
        Assert.Equal([third.ExperienceId, second.ExperienceId],
            dateFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("experienceId").GetString()!).ToArray());

        var empty = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId, EntityId: "entity-none")),
            CancellationToken.None);
        AssertSuccess(empty);
        Assert.Empty(empty.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.Result!.Value.GetProperty("continuationToken").ValueKind);

        var pageOne = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId, Limit: 2)),
            CancellationToken.None);
        AssertSuccess(pageOne);
        Assert.Equal([third.ExperienceId, second.ExperienceId],
            pageOne.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("experienceId").GetString()!).ToArray());
        var pageToken = pageOne.Result!.Value.GetProperty("continuationToken").GetString();
        Assert.NotNull(pageToken);
        Assert.Matches("^[A-Za-z0-9_-]{1,512}$", pageToken);

        var pageTwo = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, Limit: 200, ContinuationToken: pageToken)),
            CancellationToken.None);
        AssertSuccess(pageTwo);
        Assert.Equal([first.ExperienceId],
            pageTwo.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("experienceId").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null,
            pageTwo.Result!.Value.GetProperty("continuationToken").ValueKind);

        var tampered = FlipToken(pageToken!);
        var tamperedResponse = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, ContinuationToken: tampered)),
            CancellationToken.None);
        AssertError(tamperedResponse, "invalid_request");

        var mismatched = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, Outcome: "succeeded", ContinuationToken: pageToken)),
            CancellationToken.None);
        AssertError(mismatched, "invalid_request");

        var emptyForUnknownEntity = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId, EntityId: "missing")),
            CancellationToken.None);
        AssertSuccess(emptyForUnknownEntity);
        Assert.Empty(emptyForUnknownEntity.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,
            emptyForUnknownEntity.Result!.Value.GetProperty("continuationToken").ValueKind);

        // The same public state remains isolated from the other stored scope.
        Assert.Equal("scope-b", otherScope.ScopeId);
    }

    [Fact]
    public async Task ExperienceGetReturnsExactSingleSectionsDeterministicallyAndIsolated()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", ScopeId);
        await fixture.InsertEntityAsync("entity-b", ScopeId);
        await fixture.InsertArtifactAsync("artifact-a", ScopeId);
        await fixture.InsertArtifactAsync("artifact-b", ScopeId);

        var experience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "get-task-1",
            SessionId = "get-session-1",
            ScopeId = ScopeId,
            Objective = "GET_OBJECTIVE_MARKER",
            ExecutionSummary = "GET_EXECUTION_MARKER",
            OutcomeSummary = "GET_OUTCOME_MARKER",
            DecisionSummary = "GET_DECISION_SUMMARY_MARKER",
            Outcome = ExperienceOutcome.Partial,
            Importance = 77,
            Sensitivity = ExperienceSensitivity.Personal,
            RetentionClass = ExperienceRetentionClass.Long,
            SourceTrust = ExperienceSourceTrust.TrustedUser,
            PolicyVersion = "m1b-v1",
            StartedUtc = BaseTime.AddMinutes(-4),
            CompletedUtc = BaseTime.AddMinutes(-1),
            LastVerifiedUtc = BaseTime.AddMinutes(-3),
            DerivedStale = true,
            AttemptId = "get-attempt-1",
            Decisions =
            [
                new DecisionDraft { Summary = "GET_DECISION_TWO", Rationale = "GET_RATIONALE_TWO" },
                new DecisionDraft { Summary = "GET_DECISION_ONE" }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    SourceRef = "step-1",
                    ScopeId = ScopeId,
                    Text = "GET_FOLLOWUP_ONE",
                    DueUtc = BaseTime.AddDays(1),
                    Priority = "high",
                    State = FollowUpState.Open
                },
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.User,
                    ScopeId = ScopeId,
                    Text = "GET_FOLLOWUP_TWO",
                    Priority = "normal",
                    State = FollowUpState.Suggested
                }
            ],
            EntityIds = ["entity-b", "entity-a"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-b",
                    Role = ExperienceArtifactRole.Produced
                },
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Referenced
                }
            ]
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var emptyChild = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "get-task-empty",
            ScopeId = ScopeId,
            Objective = "GET_EMPTY_CHILD_OBJECTIVE",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "get-attempt-empty"
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var crossScope = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "get-task-other-scope",
            ScopeId = "scope-b",
            Objective = "GET_CROSS_SCOPE_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "get-attempt-other-scope"
        });

        var overview = await fixture.GetSectionAsync(experience.ExperienceId, "overview");
        Assert.Equal(
            new[]
            {
                "completedUtc", "contentHash", "createdUtc", "derivedStale", "experienceId",
                "lastVerifiedUtc", "outcome", "scopeId", "sessionId", "startedUtc", "status", "taskId"
            },
            overview.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(experience.ExperienceId, overview.GetProperty("experienceId").GetString());
        Assert.Equal(experience.TaskId, overview.GetProperty("taskId").GetString());
        Assert.Equal("get-session-1", overview.GetProperty("sessionId").GetString());
        Assert.Equal(ScopeId, overview.GetProperty("scopeId").GetString());
        Assert.Equal("partial", overview.GetProperty("outcome").GetString());
        Assert.Equal("active", overview.GetProperty("status").GetString());
        Assert.Equal(ExperiencePolicy.Format(experience.CreatedUtc),
            overview.GetProperty("createdUtc").GetString());
        Assert.Equal(ExperiencePolicy.Format(BaseTime.AddMinutes(-4)),
            overview.GetProperty("startedUtc").GetString());
        Assert.Equal(ExperiencePolicy.Format(BaseTime.AddMinutes(-1)),
            overview.GetProperty("completedUtc").GetString());
        Assert.Equal(ExperiencePolicy.Format(BaseTime.AddMinutes(-3)),
            overview.GetProperty("lastVerifiedUtc").GetString());
        Assert.Equal(experience.ContentHash, overview.GetProperty("contentHash").GetString());
        Assert.True(overview.GetProperty("derivedStale").GetBoolean());
        AssertNoMarkers(overview, "GET_OBJECTIVE_MARKER", "GET_EXECUTION_MARKER",
            "GET_OUTCOME_MARKER", "GET_DECISION_SUMMARY_MARKER", "GET_DECISION_ONE",
            "GET_FOLLOWUP_ONE", "artifact-a", "entity-a");

        var objective = await fixture.GetSectionAsync(experience.ExperienceId, "objective");
        Assert.Equal(
            new[] { "contentHash", "experienceId", "objective", "objectiveHash", "scopeId", "taskId" },
            objective.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal("GET_OBJECTIVE_MARKER", objective.GetProperty("objective").GetString());
        Assert.Equal(experience.ObjectiveHash, objective.GetProperty("objectiveHash").GetString());
        Assert.Equal(experience.ContentHash, objective.GetProperty("contentHash").GetString());
        AssertNoMarkers(objective, "GET_EXECUTION_MARKER", "GET_OUTCOME_MARKER",
            "GET_DECISION_SUMMARY_MARKER", "GET_FOLLOWUP_ONE");

        var summaries = await fixture.GetSectionAsync(experience.ExperienceId, "summaries");
        Assert.Equal(
            new[]
            {
                "contentHash", "decisionSummary", "executionSummary", "experienceId",
                "outcomeSummary", "scopeId"
            },
            summaries.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal("GET_EXECUTION_MARKER", summaries.GetProperty("executionSummary").GetString());
        Assert.Equal("GET_OUTCOME_MARKER", summaries.GetProperty("outcomeSummary").GetString());
        Assert.Equal("GET_DECISION_SUMMARY_MARKER",
            summaries.GetProperty("decisionSummary").GetString());
        Assert.Equal(experience.ContentHash, summaries.GetProperty("contentHash").GetString());
        AssertNoMarkers(summaries, "GET_OBJECTIVE_MARKER", "GET_DECISION_ONE", "GET_FOLLOWUP_ONE");

        var decisions = await fixture.GetSectionAsync(experience.ExperienceId, "decisions");
        Assert.Equal(
            new[] { "continuationToken", "experienceId", "items" },
            decisions.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(JsonValueKind.Null, decisions.GetProperty("continuationToken").ValueKind);
        var decisionItems = decisions.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(
            experience.Decisions.OrderBy(item => item.DecidedUtc)
                .ThenBy(item => item.DecisionId, StringComparer.Ordinal)
                .Select(item => item.DecisionId),
            decisionItems.Select(item => item.GetProperty("decisionId").GetString()!));
        Assert.Equal(
            experience.Decisions.OrderBy(item => item.DecidedUtc)
                .ThenBy(item => item.DecisionId, StringComparer.Ordinal)
                .Select(item => item.Summary),
            decisionItems.Select(item => item.GetProperty("summary").GetString()!));
        Assert.All(decisionItems, item =>
            Assert.Equal(experience.ExperienceId, item.GetProperty("experienceId").GetString()));
        AssertNoMarkers(decisions, "GET_OBJECTIVE_MARKER", "GET_FOLLOWUP_ONE");

        var followUps = await fixture.GetSectionAsync(experience.ExperienceId, "followups");
        Assert.Equal(
            new[] { "continuationToken", "experienceId", "items" },
            followUps.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(JsonValueKind.Null, followUps.GetProperty("continuationToken").ValueKind);
        var followUpItems = followUps.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, followUpItems.Length);
        Assert.Equal("GET_FOLLOWUP_ONE", followUpItems[0].GetProperty("text").GetString());
        Assert.Equal("GET_FOLLOWUP_TWO", followUpItems[1].GetProperty("text").GetString());
        Assert.Equal("experience", followUpItems[0].GetProperty("sourceKind").GetString());
        Assert.Equal("step-1", followUpItems[0].GetProperty("sourceRef").GetString());
        Assert.Equal("user", followUpItems[1].GetProperty("sourceKind").GetString());
        Assert.Equal("open", followUpItems[0].GetProperty("state").GetString());
        Assert.Equal("suggested", followUpItems[1].GetProperty("state").GetString());
        Assert.Equal(ExperiencePolicy.Format(BaseTime.AddDays(1)),
            followUpItems[0].GetProperty("dueUtc").GetString());
        Assert.Matches("^[0-9a-f]{64}$", followUpItems[0].GetProperty("version").GetString());
        Assert.Matches("^[0-9a-f]{64}$", followUpItems[1].GetProperty("version").GetString());
        Assert.NotEqual(
            followUpItems[0].GetProperty("version").GetString(),
            followUpItems[1].GetProperty("version").GetString());
        Assert.False(followUpItems[0].TryGetProperty("decidedBy", out _));
        AssertNoMarkers(followUps, "GET_OBJECTIVE_MARKER", "GET_DECISION_ONE");

        var entities = await fixture.GetSectionAsync(experience.ExperienceId, "entities");
        Assert.Equal(
            new[] { "continuationToken", "experienceId", "items" },
            entities.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(["entity-a", "entity-b"],
            entities.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("entityId").GetString()!).ToArray());
        Assert.All(entities.GetProperty("items").EnumerateArray(), item =>
        {
            Assert.Equal(new[] { "entityId", "experienceId" },
                item.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
            Assert.Equal(experience.ExperienceId, item.GetProperty("experienceId").GetString());
        });

        var artifacts = await fixture.GetSectionAsync(experience.ExperienceId, "artifacts");
        Assert.Equal(
            new[] { "continuationToken", "experienceId", "items" },
            artifacts.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(["artifact-a", "artifact-b"],
            artifacts.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("artifactId").GetString()!).ToArray());
        Assert.Equal(["referenced", "produced"],
            artifacts.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("role").GetString()!).ToArray());
        Assert.All(artifacts.GetProperty("items").EnumerateArray(), item =>
            Assert.Equal(new[] { "artifactId", "experienceId", "role" },
                item.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray()));

        foreach (var section in new[] { "decisions", "followups", "entities", "artifacts" })
        {
            var empty = await fixture.GetSectionAsync(emptyChild.ExperienceId, section);
            Assert.Empty(empty.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, empty.GetProperty("continuationToken").ValueKind);
        }

        // Child paging and token binding.
        var decisionPageOne = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, experience.ExperienceId, "decisions", Limit: 1)),
            CancellationToken.None);
        AssertSuccess(decisionPageOne);
        var decisionToken = decisionPageOne.Result!.Value.GetProperty("continuationToken").GetString();
        Assert.NotNull(decisionToken);
        Assert.Single(decisionPageOne.Result!.Value.GetProperty("items").EnumerateArray());
        var decisionPageTwo = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, experience.ExperienceId, "decisions",
                    ContinuationToken: decisionToken)),
            CancellationToken.None);
        AssertSuccess(decisionPageTwo);
        Assert.Single(decisionPageTwo.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,
            decisionPageTwo.Result!.Value.GetProperty("continuationToken").ValueKind);

        var wrongSection = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, experience.ExperienceId, "entities",
                    ContinuationToken: decisionToken)),
            CancellationToken.None);
        AssertError(wrongSection, "invalid_request");

        var wrongExperience = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, emptyChild.ExperienceId, "decisions",
                    ContinuationToken: decisionToken)),
            CancellationToken.None);
        AssertError(wrongExperience, "invalid_request");

        var tamperedToken = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, experience.ExperienceId, "decisions",
                    ContinuationToken: FlipToken(decisionToken!))),
            CancellationToken.None);
        AssertError(tamperedToken, "invalid_request");

        var missing = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, "missing-experience", "overview")),
            CancellationToken.None);
        AssertError(missing, "not_found");

        var crossScopeRead = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, crossScope.ExperienceId, "overview")),
            CancellationToken.None);
        AssertError(crossScopeRead, "not_found");

        Assert.Equal("scope-b", crossScope.ScopeId);
    }

    [Fact]
    public async Task FollowUpListFiltersOrdersPaginatesAndIsolatesScopes()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        var experience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "fu-list-task",
            ScopeId = ScopeId,
            Objective = "FOLLOWUP_LIST_OBJECTIVE",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "fu-list-attempt"
        });

        var first = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = ScopeId,
                Text = "FU_LIST_ONE",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = ScopeId,
                Text = "FU_LIST_TWO",
                Priority = "high",
                State = FollowUpState.Suggested
            }, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.InsertProactiveFollowUpAsync("proactive-fu", ScopeId, "FU_LIST_PROACTIVE");

        var otherExperience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "fu-list-other-scope-task",
            ScopeId = "scope-b",
            Objective = "OTHER_SCOPE_FU_OBJECTIVE",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "fu-list-other-scope-attempt",
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-b",
                    Text = "FU_LIST_CROSS_SCOPE",
                    Priority = "normal"
                }
            ]
        });

        var all = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId)),
            CancellationToken.None);
        AssertSuccess(all);
        var allItems = all.Result!.Value.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, allItems.Length);
        Assert.Equal(new[] { "proactive-fu", second.FollowUpId, first.FollowUpId },
            allItems.Select(item => item.GetProperty("followUpId").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, all.Result!.Value.GetProperty("continuationToken").ValueKind);
        Assert.DoesNotContain(allItems, item => item.GetProperty("text").GetString() == "FU_LIST_CROSS_SCOPE");
        Assert.False(allItems[0].TryGetProperty("experienceId", out var proactiveExperience)
            && proactiveExperience.ValueKind != JsonValueKind.Null);
        Assert.DoesNotContain("FU_LIST_CROSS_SCOPE", all.Result!.Value.GetRawText(), StringComparison.Ordinal);

        var experienceFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId)),
            CancellationToken.None);
        AssertSuccess(experienceFiltered);
        Assert.Equal([second.FollowUpId, first.FollowUpId],
            experienceFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("followUpId").GetString()!).ToArray());

        var stateFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId, State: "suggested")),
            CancellationToken.None);
        AssertSuccess(stateFiltered);
        Assert.Equal([second.FollowUpId],
            stateFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("followUpId").GetString()!).ToArray());

        var sourceFiltered = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId, SourceKind: "user")),
            CancellationToken.None);
        AssertSuccess(sourceFiltered);
        Assert.Equal(["proactive-fu", second.FollowUpId],
            sourceFiltered.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("followUpId").GetString()!).ToArray());

        var empty = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId, State: "completed")),
            CancellationToken.None);
        AssertSuccess(empty);
        Assert.Empty(empty.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.Result!.Value.GetProperty("continuationToken").ValueKind);

        var pageOne = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId, Limit: 2)),
            CancellationToken.None);
        AssertSuccess(pageOne);
        Assert.Equal([ "proactive-fu", second.FollowUpId],
            pageOne.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("followUpId").GetString()!).ToArray());
        var token = pageOne.Result!.Value.GetProperty("continuationToken").GetString();
        Assert.NotNull(token);
        var pageTwo = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, Limit: 2, ContinuationToken: token)),
            CancellationToken.None);
        AssertSuccess(pageTwo);
        Assert.Equal([first.FollowUpId],
            pageTwo.Result!.Value.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("followUpId").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, pageTwo.Result!.Value.GetProperty("continuationToken").ValueKind);

        var mismatched = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, State: "open", ContinuationToken: token)),
            CancellationToken.None);
        AssertError(mismatched, "invalid_request");

        var crossOperationToken = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, ContinuationToken: token)),
            CancellationToken.None);
        AssertError(crossOperationToken, "invalid_request");

        var unknownExperience = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: "missing-experience")),
            CancellationToken.None);
        AssertError(unknownExperience, "not_found");

        var otherScopeExperience = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: otherExperience.ExperienceId)),
            CancellationToken.None);
        AssertError(otherScopeExperience, "not_found");
    }

    [Fact]
    public async Task ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", ScopeId);
        await fixture.InsertArtifactAsync("artifact-a", ScopeId);
        var experience = await fixture.RecordRichExperienceAsync("correct-task");
        var unrelated = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "correct-task-other-scope",
            ScopeId = "scope-b",
            Objective = "CORRECT_OTHER_SCOPE_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "correct-other-attempt"
        });

        var beforeOverview = await fixture.GetSectionAsync(experience.ExperienceId, "overview");
        var beforeObjective = await fixture.GetSectionAsync(experience.ExperienceId, "objective");
        var beforeDecisions = await fixture.GetSectionAsync(experience.ExperienceId, "decisions");
        var beforeEntities = await fixture.GetSectionAsync(experience.ExperienceId, "entities");
        var beforeArtifacts = await fixture.GetSectionAsync(experience.ExperienceId, "artifacts");
        fixture.Clock.Advance(TimeSpan.FromMinutes(7));

        const string newExecution = "CORRECT_NEW_EXECUTION_MARKER";
        const string newDecision = "CORRECT_NEW_DECISION_SUMMARY_MARKER";
        var newHash = ExpectedContentHash(
            experience.Objective, experience.Outcome, newExecution, null, newDecision);
        var request = new ExperienceCorrectRequest(
            ScopeId, experience.ExperienceId, "ipc-corr-1", experience.ContentHash,
            "user_correction", newExecution, null, newDecision);
        var corrected = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, request), CancellationToken.None);
        AssertSuccess(corrected);
        var result = corrected.Result!.Value;
        Assert.Equal(
            new[] { "changedFields", "contentHash", "experienceId", "scopeId", "taskId" },
            result.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(experience.ExperienceId, result.GetProperty("experienceId").GetString());
        Assert.Equal(experience.TaskId, result.GetProperty("taskId").GetString());
        Assert.Equal(ScopeId, result.GetProperty("scopeId").GetString());
        Assert.Equal(newHash, result.GetProperty("contentHash").GetString());
        Assert.Equal(
            new[] { "decisionSummary", "executionSummary", "outcomeSummary" },
            result.GetProperty("changedFields").EnumerateArray().Select(item => item.GetString()!).ToArray());

        var afterOverview = await fixture.GetSectionAsync(experience.ExperienceId, "overview");
        Assert.Equal(beforeOverview.GetProperty("experienceId").GetString(),
            afterOverview.GetProperty("experienceId").GetString());
        Assert.Equal(beforeOverview.GetProperty("taskId").GetString(),
            afterOverview.GetProperty("taskId").GetString());
        Assert.Equal(beforeOverview.GetProperty("sessionId").GetString(),
            afterOverview.GetProperty("sessionId").GetString());
        Assert.Equal(beforeOverview.GetProperty("scopeId").GetString(),
            afterOverview.GetProperty("scopeId").GetString());
        Assert.Equal(beforeOverview.GetProperty("outcome").GetString(),
            afterOverview.GetProperty("outcome").GetString());
        Assert.Equal(beforeOverview.GetProperty("status").GetString(),
            afterOverview.GetProperty("status").GetString());
        Assert.Equal(beforeOverview.GetProperty("createdUtc").GetString(),
            afterOverview.GetProperty("createdUtc").GetString());
        Assert.Equal(beforeOverview.GetProperty("startedUtc").GetString(),
            afterOverview.GetProperty("startedUtc").GetString());
        Assert.Equal(beforeOverview.GetProperty("completedUtc").GetString(),
            afterOverview.GetProperty("completedUtc").GetString());
        Assert.Equal(beforeOverview.GetProperty("lastVerifiedUtc").GetString(),
            afterOverview.GetProperty("lastVerifiedUtc").GetString());
        Assert.Equal(beforeOverview.GetProperty("derivedStale").GetBoolean(),
            afterOverview.GetProperty("derivedStale").GetBoolean());
        Assert.True(afterOverview.GetProperty("derivedStale").GetBoolean());
        Assert.Equal(newHash, afterOverview.GetProperty("contentHash").GetString());

        var afterObjective = await fixture.GetSectionAsync(experience.ExperienceId, "objective");
        Assert.Equal(beforeObjective.GetProperty("objective").GetString(),
            afterObjective.GetProperty("objective").GetString());
        Assert.Equal(beforeObjective.GetProperty("objectiveHash").GetString(),
            afterObjective.GetProperty("objectiveHash").GetString());
        Assert.Equal(newHash, afterObjective.GetProperty("contentHash").GetString());

        var afterSummaries = await fixture.GetSectionAsync(experience.ExperienceId, "summaries");
        Assert.Equal(newExecution, afterSummaries.GetProperty("executionSummary").GetString());
        Assert.False(afterSummaries.TryGetProperty("outcomeSummary", out _));
        Assert.Equal(newDecision, afterSummaries.GetProperty("decisionSummary").GetString());
        Assert.Equal(newHash, afterSummaries.GetProperty("contentHash").GetString());

        var afterDecisions = await fixture.GetSectionAsync(experience.ExperienceId, "decisions");
        Assert.Equal(beforeDecisions.GetRawText(), afterDecisions.GetRawText());
        var afterFollowUps = await fixture.GetSectionAsync(experience.ExperienceId, "followups");
        Assert.Contains("CORRECT_FOLLOWUP_MARKER", afterFollowUps.GetRawText(), StringComparison.Ordinal);
        var afterEntities = await fixture.GetSectionAsync(experience.ExperienceId, "entities");
        Assert.Equal(beforeEntities.GetRawText(), afterEntities.GetRawText());
        var afterArtifacts = await fixture.GetSectionAsync(experience.ExperienceId, "artifacts");
        Assert.Equal(beforeArtifacts.GetRawText(), afterArtifacts.GetRawText());

        var auditRows = await fixture.AuditRowsAsync("experience.corrected");
        var audit = Assert.Single(auditRows);
        Assert.Equal("experience.corrected:ipc-corr-1", audit.EventKey);
        using (var document = JsonDocument.Parse(audit.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal(experience.ExperienceId, root.GetProperty("experienceId").GetString());
            Assert.Equal(experience.TaskId, root.GetProperty("taskId").GetString());
            Assert.Equal(ScopeId, root.GetProperty("scopeId").GetString());
            Assert.Equal(experience.ContentHash, root.GetProperty("oldContentHash").GetString());
            Assert.Equal(newHash, root.GetProperty("newContentHash").GetString());
            Assert.Equal("user_correction", root.GetProperty("reasonCode").GetString());
            Assert.Equal("ipc-corr-1", root.GetProperty("operationId").GetString());
            Assert.Equal(
                ["decisionSummary", "executionSummary", "outcomeSummary"],
                root.GetProperty("changedFields").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray());
        }

        AssertSanitizedJson(audit.DetailsJson,
            "CORRECT_OBJECTIVE_MARKER", "CORRECT_OLD_EXECUTION_MARKER",
            "CORRECT_OLD_OUTCOME_MARKER", "CORRECT_OLD_DECISION_MARKER",
            newExecution, newDecision, "CORRECT_DECISION_CHILD_MARKER",
            "CORRECT_FOLLOWUP_MARKER", "CORRECT_PRIORITY_MARKER", "entity-a", "artifact-a");

        // Identical replay is idempotent; different params reuse the operation ID conflict.
        var replayed = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, request), CancellationToken.None);
        AssertSuccess(replayed);
        Assert.Equal(result.GetRawText(), replayed.Result!.Value.GetRawText());
        Assert.Single(await fixture.AuditRowsAsync("experience.corrected"));

        var conflictRequest = request with { ExecutionSummary = "CORRECT_CONFLICT_MARKER" };
        var conflict = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, conflictRequest), CancellationToken.None);
        AssertError(conflict, Protocol.OperationIdConflict);
        var conflictAudits = await fixture.AuditRowsAsync("experience.correct_conflict");
        var conflictAudit = Assert.Single(conflictAudits);
        Assert.StartsWith("experience.correct_conflict:ipc-corr-1:", conflictAudit.EventKey);
        AssertSanitizedJson(conflictAudit.DetailsJson,
            "CORRECT_OBJECTIVE_MARKER", newExecution, "CORRECT_CONFLICT_MARKER",
            newDecision, "CORRECT_DECISION_CHILD_MARKER");
        var repeatedConflict = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, conflictRequest), CancellationToken.None);
        AssertError(repeatedConflict, Protocol.OperationIdConflict);
        Assert.Single(await fixture.AuditRowsAsync("experience.correct_conflict"));

        // Stale hash, no-op, unknown/cross-scope/non-active targets.
        var stale = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "ipc-corr-stale", experience.ContentHash,
                "user_correction", "CORRECT_STALE_MARKER", null, newDecision)),
            CancellationToken.None);
        AssertError(stale, Protocol.Conflict);

        var noOp = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "ipc-corr-noop", newHash,
                "user_correction", newExecution, null, newDecision)),
            CancellationToken.None);
        AssertError(noOp, "invalid_request");

        var unknown = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, "missing-experience", "ipc-corr-missing", newHash,
                "user_correction", "CORRECT_MISSING_MARKER", null, null)),
            CancellationToken.None);
        AssertError(unknown, Protocol.NotFound);

        var crossScope = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, unrelated.ExperienceId, "ipc-corr-cross", newHash,
                "user_correction", "CORRECT_CROSS_MARKER", null, null)),
            CancellationToken.None);
        AssertError(crossScope, Protocol.NotFound);

        await fixture.ExecuteAsync(
            "UPDATE TaskExperiences SET status='archived' WHERE experience_id=$id;",
            ("$id", experience.ExperienceId));
        var archived = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "ipc-corr-archived", newHash,
                "user_correction", "CORRECT_ARCHIVED_MARKER", null, newDecision)),
            CancellationToken.None);
        AssertError(archived, Protocol.Conflict);
        await fixture.ExecuteAsync(
            "UPDATE TaskExperiences SET status='active' WHERE experience_id=$id;",
            ("$id", experience.ExperienceId));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        const string laterExecution = "CORRECT_LATER_EXECUTION_MARKER";
        var laterHash = ExpectedContentHash(
            experience.Objective, experience.Outcome, laterExecution, null, newDecision);
        var later = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "ipc-corr-2", newHash,
                "user_correction", laterExecution, null, newDecision)),
            CancellationToken.None);
        AssertSuccess(later);
        Assert.Equal(laterHash, later.Result!.Value.GetProperty("contentHash").GetString());

        var priorReplay = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, request), CancellationToken.None);
        AssertError(priorReplay, Protocol.Conflict);

        Assert.Single(await fixture.AuditRowsAsync("experience.corrected"),
            row => row.EventKey == "experience.corrected:ipc-corr-1");
        Assert.DoesNotContain("CORRECT_OBJECTIVE_MARKER",
            conflictAudit.DetailsJson, StringComparison.Ordinal);
        fixture.AssertLogsDoNotContain(
            "CORRECT_OBJECTIVE_MARKER", newExecution, newDecision, "CORRECT_CONFLICT_MARKER",
            "CORRECT_MISSING_MARKER", "CORRECT_CROSS_MARKER", "CORRECT_ARCHIVED_MARKER");
    }

    [Fact]
    public async Task FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        var experience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "fu-update-task",
            ScopeId = ScopeId,
            Objective = "FOLLOWUP_UPDATE_OBJECTIVE",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "fu-update-attempt"
        });
        var due = BaseTime.AddDays(1).ToOffset(TimeSpan.FromHours(2));
        var open = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                SourceRef = "FU_SOURCE_REF_MARKER",
                ScopeId = ScopeId,
                Text = "FU_ORIGINAL_TEXT_MARKER",
                DueUtc = due,
                Priority = "normal",
                State = FollowUpState.Open,
                DecidedBy = "legacy-marker"
            }, CancellationToken.None);
        var suggested = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = ScopeId,
                Text = "FU_SUGGESTED_TEXT_MARKER",
                Priority = "normal",
                State = FollowUpState.Suggested
            }, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));

        var listedOpen = await fixture.GetFollowUpAsync(open.FollowUpId);
        Assert.Equal(ExperiencePolicy.ComputeFollowUpVersion(open),
            listedOpen.GetProperty("version").GetString());

        // Same-state non-terminal edit preserves decidedBy and null due clears.
        const string editedText = "FU_EDITED_TEXT_MARKER";
        const string editedPriority = "FU_EDITED_PRIORITY_MARKER";
        var editRequest = new FollowUpUpdateRequest(
            ScopeId, open.FollowUpId, "fu-ipc-edit-1", ExperiencePolicy.ComputeFollowUpVersion(open),
            "edit", editedText, null, editedPriority, "open");
        var edited = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, editRequest), CancellationToken.None);
        AssertSuccess(edited);
        var editedView = edited.Result!.Value;
        Assert.Equal(open.FollowUpId, editedView.GetProperty("followUpId").GetString());
        Assert.Equal(open.ExperienceId, editedView.GetProperty("experienceId").GetString());
        Assert.Equal("experience", editedView.GetProperty("sourceKind").GetString());
        Assert.Equal("FU_SOURCE_REF_MARKER", editedView.GetProperty("sourceRef").GetString());
        Assert.Equal(ScopeId, editedView.GetProperty("scopeId").GetString());
        Assert.Equal(editedText, editedView.GetProperty("text").GetString());
        Assert.False(editedView.TryGetProperty("dueUtc", out _));
        Assert.Equal(editedPriority, editedView.GetProperty("priority").GetString());
        Assert.Equal("open", editedView.GetProperty("state").GetString());
        Assert.Equal("legacy-marker", editedView.GetProperty("decidedBy").GetString());
        Assert.Equal(ExperiencePolicy.Format(open.CreatedUtc),
            editedView.GetProperty("createdUtc").GetString());
        Assert.Equal(ExperiencePolicy.Format(fixture.Clock.UtcNow),
            editedView.GetProperty("updatedUtc").GetString());
        var editedVersion = editedView.GetProperty("version").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", editedVersion);
        Assert.NotEqual(ExperiencePolicy.ComputeFollowUpVersion(open), editedVersion);

        // Idempotent replay of the same-state edit operation returns the recorded result.
        var replay = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, editRequest), CancellationToken.None);
        AssertSuccess(replay);
        Assert.Equal(editedView.GetProperty("text").GetString(),
            replay.Result!.Value.GetProperty("text").GetString());
        Assert.Equal(editedView.GetProperty("version").GetString(),
            replay.Result!.Value.GetProperty("version").GetString());

        // No-op same-state update rejected without audit.
        var noOp = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, open.FollowUpId, "fu-ipc-noop", editedVersion, "edit",
                editedText, null, editedPriority, "open")), CancellationToken.None);
        AssertError(noOp, "invalid_request");

        // Backwards open -> suggested transition rejected.
        var backwards = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, open.FollowUpId, "fu-ipc-backwards", editedVersion, "edit",
                editedText, null, editedPriority, "suggested")), CancellationToken.None);
        AssertError(backwards, Protocol.Conflict);

        // Stale version rejected without overwrim.
        var stale = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, open.FollowUpId, "fu-ipc-stale", ExperiencePolicy.ComputeFollowUpVersion(open),
                "edit", "FU_STALE_TEXT_MARKER", null, editedPriority, "open")),
            CancellationToken.None);
        AssertError(stale, Protocol.Conflict);

        // Open -> accepted sets runtime "owner" provenance.
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var acceptRequest = new FollowUpUpdateRequest(
            ScopeId, open.FollowUpId, "fu-ipc-accept", editedVersion, "accept",
            editedText, null, editedPriority, "accepted");
        var accepted = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, acceptRequest), CancellationToken.None);
        AssertSuccess(accepted);
        Assert.Equal("accepted", accepted.Result!.Value.GetProperty("state").GetString());
        Assert.Equal("owner", accepted.Result!.Value.GetProperty("decidedBy").GetString());
        var acceptedVersion = accepted.Result!.Value.GetProperty("version").GetString()!;
        Assert.NotEqual(editedVersion, acceptedVersion);

        // Same-state accepted edit allowed and preserves "owner".
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        const string acceptedEditedText = "FU_ACCEPTED_EDIT_MARKER";
        var acceptedEdit = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, open.FollowUpId, "fu-ipc-accepted-edit", acceptedVersion, "edit",
                acceptedEditedText, due, editedPriority, "accepted")), CancellationToken.None);
        AssertSuccess(acceptedEdit);
        Assert.Equal("accepted", acceptedEdit.Result!.Value.GetProperty("state").GetString());
        Assert.Equal("owner", acceptedEdit.Result!.Value.GetProperty("decidedBy").GetString());
        Assert.Equal(ExperiencePolicy.Format(due),
            acceptedEdit.Result!.Value.GetProperty("dueUtc").GetString());
        var acceptedEditedVersion = acceptedEdit.Result!.Value.GetProperty("version").GetString()!;

        // Replaying the earlier accept operation now conflicts because state advanced.
        var advancedReplay = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, acceptRequest), CancellationToken.None);
        AssertError(advancedReplay, Protocol.Conflict);

        // Accepted -> completed; terminal same-state edit and reopening both conflict.
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var completed = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, open.FollowUpId, "fu-ipc-complete", acceptedEditedVersion, "complete",
                acceptedEditedText, due, editedPriority, "completed")), CancellationToken.None);
        AssertSuccess(completed);
        Assert.Equal("completed", completed.Result!.Value.GetProperty("state").GetString());
        Assert.Equal("owner", completed.Result!.Value.GetProperty("decidedBy").GetString());
        var completedVersion = completed.Result!.Value.GetProperty("version").GetString()!;

        foreach (var (operationId, state, text, code) in new[]
                 {
                     ("fu-ipc-terminal-edit", "completed", "FU_TERMINAL_EDIT_MARKER", Protocol.Conflict),
                     ("fu-ipc-reopen", "accepted", "FU_REOPEN_MARKER", Protocol.Conflict),
                     ("fu-ipc-expire", "expired", acceptedEditedText, Protocol.Conflict)
                 })
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                    ScopeId, open.FollowUpId, operationId, completedVersion, "edit",
                    text, due, editedPriority, state)), CancellationToken.None);
            AssertError(response, code);
        }

        // Suggested -> completed disallowed; suggested -> accepted allowed.
        var suggestedVersion = ExperiencePolicy.ComputeFollowUpVersion(suggested);
        var suggestedToCompleted = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, suggested.FollowUpId, "fu-ipc-sugg-complete", suggestedVersion, "edit",
                "FU_SUGGESTED_TEXT_MARKER", null, "normal", "completed")), CancellationToken.None);
        AssertError(suggestedToCompleted, Protocol.Conflict);
        var suggestedToAccepted = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, suggested.FollowUpId, "fu-ipc-sugg-accept", suggestedVersion, "accept",
                "FU_SUGGESTED_TEXT_MARKER", null, "normal", "accepted")), CancellationToken.None);
        AssertSuccess(suggestedToAccepted);
        Assert.Equal("owner", suggestedToAccepted.Result!.Value.GetProperty("decidedBy").GetString());

        // Replaying the earlier same-state edit operation after state advanced returns conflict.
        var replayAfterAdvance = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, editRequest), CancellationToken.None);
        AssertError(replayAfterAdvance, Protocol.Conflict);

        var conflictRequest = editRequest with { Text = "FU_CONFLICT_TEXT_MARKER" };
        var conflict = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, conflictRequest), CancellationToken.None);
        AssertError(conflict, Protocol.OperationIdConflict);
        var conflictAudits = await fixture.AuditRowsAsync("followup.update_conflict");
        var conflictAudit = Assert.Single(conflictAudits);
        Assert.StartsWith("followup.update_conflict:fu-ipc-edit-1:", conflictAudit.EventKey);
        AssertSanitizedJson(conflictAudit.DetailsJson,
            "FU_ORIGINAL_TEXT_MARKER", editedText, "FU_CONFLICT_TEXT_MARKER",
            editedPriority, "FU_SOURCE_REF_MARKER", "legacy-marker");
        var repeatedConflict = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, conflictRequest), CancellationToken.None);
        AssertError(repeatedConflict, Protocol.OperationIdConflict);
        Assert.Single(await fixture.AuditRowsAsync("followup.update_conflict"));

        // Unknown row returns not_found; immutable/unknown fields rejected by strict DTO test.
        var missing = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, "missing-followup", "fu-ipc-missing", editedVersion, "edit",
                "FU_MISSING_MARKER", null, "normal", "open")), CancellationToken.None);
        AssertError(missing, Protocol.NotFound);

        // Concurrent IPC updates with the same expected version: exactly one wins.
        var concurrentExperience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "fu-concurrent-task",
            ScopeId = ScopeId,
            Objective = "FOLLOWUP_CONCURRENT_OBJECTIVE",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "fu-concurrent-attempt"
        });
        var concurrentFollowUp = await fixture.Store.AddFollowUpAsync(
            concurrentExperience.ExperienceId, ScopeId, new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = ScopeId,
                Text = "FU_CONCURRENT_ORIGINAL_MARKER",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        var concurrentVersion = ExperiencePolicy.ComputeFollowUpVersion(concurrentFollowUp);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var updateOne = fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, concurrentFollowUp.FollowUpId, "fu-ipc-concurrent-1", concurrentVersion,
                "edit", "FU_CONCURRENT_ONE_MARKER", null, "normal", "open")), CancellationToken.None);
        var updateTwo = fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, concurrentFollowUp.FollowUpId, "fu-ipc-concurrent-2", concurrentVersion,
                "edit", "FU_CONCURRENT_TWO_MARKER", null, "normal", "open")), CancellationToken.None);
        var concurrentResponses = await Task.WhenAll(updateOne, updateTwo);
        Assert.Equal(1, concurrentResponses.Count(response => response.Status == "ok"));
        Assert.Equal(1, concurrentResponses.Count(response => response.Error?.Code == Protocol.Conflict));
        var winnerResponse = concurrentResponses.Single(response => response.Status == "ok");
        var winnerText = winnerResponse.Result!.Value.GetProperty("text").GetString();
        var concurrentStored = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery
            {
                ScopeId = ScopeId,
                ExperienceId = concurrentExperience.ExperienceId
            },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        var concurrentStoredFollowUp = Assert.Single(concurrentStored.Items);
        Assert.Equal(winnerText, concurrentStoredFollowUp.Text);
        Assert.Equal(FollowUpState.Open, concurrentStoredFollowUp.State);

        // Audit privacy across all recorded follow-up audit rows.
        var updatedAudits = await fixture.AuditRowsAsync("followup.updated");
        Assert.Contains(updatedAudits, row => row.EventKey == "followup.updated:fu-ipc-edit-1");
        foreach (var row in updatedAudits)
        {
            AssertSanitizedJson(row.DetailsJson,
                "FU_ORIGINAL_TEXT_MARKER", editedText, editedPriority, "FU_SOURCE_REF_MARKER",
                "legacy-marker", "FU_STALE_TEXT_MARKER", "FU_ACCEPTED_EDIT_MARKER",
                "FU_CONCURRENT_ORIGINAL_MARKER", "FU_CONCURRENT_ONE_MARKER",
                "FU_CONCURRENT_TWO_MARKER", "FU_SUGGESTED_TEXT_MARKER",
                "FU_TERMINAL_EDIT_MARKER", "FU_REOPEN_MARKER", "FU_CONFLICT_TEXT_MARKER");
        }

        fixture.AssertLogsDoNotContain(
            "FU_ORIGINAL_TEXT_MARKER", editedText, "FU_CONFLICT_TEXT_MARKER",
            "FU_STALE_TEXT_MARKER", "FU_ACCEPTED_EDIT_MARKER", "FU_CONCURRENT_ONE_MARKER",
            "FU_CONCURRENT_TWO_MARKER", "legacy-marker");
    }

    [Fact]
    public async Task ByteBudgetPagingAndOversizedSingleItemsReturnSanitizedResults()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        var emojiObjective = string.Concat(Enumerable.Repeat("\U0001F600", 1024));
        var largeExperiences = new List<TaskExperience>();
        for (var index = 0; index < 5; index++)
        {
            largeExperiences.Add(await fixture.RecordExperienceAsync(new ExperienceDraft
            {
                TaskId = $"budget-task-{index}",
                ScopeId = ScopeId,
                Objective = emojiObjective,
                Outcome = ExperienceOutcome.Succeeded,
                Importance = 50,
                AttemptId = $"budget-attempt-{index}"
            }));
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var expectedOrder = largeExperiences
            .OrderByDescending(item => item.CreatedUtc)
            .ThenByDescending(item => item.ExperienceId, StringComparer.Ordinal)
            .Select(item => item.ExperienceId)
            .ToArray();
        var seen = new List<string>();
        string? token = null;
        var pageCount = 0;
        do
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.ExperienceList,
                    new ExperienceListRequest(ScopeId, Limit: 200, ContinuationToken: token)),
                CancellationToken.None);
            AssertSuccess(response);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(response, ContractJson.Options).Length
                <= Protocol.MaxResultBytes);
            var items = response.Result!.Value.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            Assert.True(items.Length <= 2);
            seen.AddRange(items.Select(item => item.GetProperty("experienceId").GetString()!));
            token = response.Result!.Value.GetProperty("continuationToken").GetString();
            pageCount++;
            if (pageCount > 10)
            {
                throw new InvalidOperationException("Pagination did not terminate.");
            }
        }
        while (token is not null);

        Assert.Equal(3, pageCount);
        Assert.Equal(expectedOrder, seen);

        // Follow-up list uses the same actual-envelope byte budget and exact offsets.
        var followUpExperience = largeExperiences[0];
        var largeFollowUps = new List<FollowUp>();
        for (var index = 0; index < 5; index++)
        {
            largeFollowUps.Add(await fixture.Store.AddFollowUpAsync(
                followUpExperience.ExperienceId, ScopeId, new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = ScopeId,
                    Text = emojiObjective,
                    Priority = "normal",
                    State = FollowUpState.Open
                }, CancellationToken.None));
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var expectedFollowUpOrder = largeFollowUps
            .OrderByDescending(item => item.CreatedUtc)
            .ThenByDescending(item => item.FollowUpId, StringComparer.Ordinal)
            .Select(item => item.FollowUpId)
            .ToArray();
        var seenFollowUps = new List<string>();
        token = null;
        pageCount = 0;
        do
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.FollowUpList,
                    new FollowUpListRequest(ScopeId, Limit: 200, ContinuationToken: token)),
                CancellationToken.None);
            AssertSuccess(response);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(response, ContractJson.Options).Length
                <= Protocol.MaxResultBytes);
            var items = response.Result!.Value.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            Assert.True(items.Length <= 2);
            seenFollowUps.AddRange(items.Select(item => item.GetProperty("followUpId").GetString()!));
            token = response.Result!.Value.GetProperty("continuationToken").GetString();
            pageCount++;
            if (pageCount > 10)
            {
                throw new InvalidOperationException("Follow-up pagination did not terminate.");
            }
        }
        while (token is not null);

        Assert.Equal(3, pageCount);
        Assert.Equal(expectedFollowUpOrder, seenFollowUps);

        // A single oversized objective cannot fit and returns sanitized result_too_large.
        await fixture.InsertEntityAsync("oversized-entity", ScopeId);
        var maxEmojiObjective = string.Concat(Enumerable.Repeat("\U0001F600", 4096));
        var oversized = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "budget-oversized-task",
            ScopeId = ScopeId,
            Objective = maxEmojiObjective,
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "budget-oversized-attempt",
            EntityIds = ["oversized-entity"]
        });

        var oversizedGet = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, oversized.ExperienceId, "objective")),
            CancellationToken.None);
        AssertError(oversizedGet, Protocol.ResultTooLarge);
        Assert.DoesNotContain("\U0001F600", oversizedGet.Error!.Message, StringComparison.Ordinal);
        Assert.Equal("Response exceeds the allowed size.", oversizedGet.Error.Message);
        Assert.NotEqual("internal_error", oversizedGet.Error.Code);

        var overviewStillFits = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, oversized.ExperienceId, "overview")),
            CancellationToken.None);
        AssertSuccess(overviewStillFits);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(overviewStillFits, ContractJson.Options).Length
            <= Protocol.MaxResultBytes);

        var oversizedList = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, EntityId: "oversized-entity")),
            CancellationToken.None);
        AssertError(oversizedList, Protocol.ResultTooLarge);
        Assert.Equal("Response exceeds the allowed size.", oversizedList.Error!.Message);
        Assert.NotEqual("internal_error", oversizedList.Error.Code);

        // Child section byte budget: one large decision fits per page, continuation offset exact.
        var decisionExperience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "budget-child-task",
            ScopeId = ScopeId,
            Objective = "BUDGET_CHILD_OBJECTIVE",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "budget-child-attempt"
        });
        for (var index = 0; index < 2; index++)
        {
            await fixture.Store.AddDecisionAsync(
                decisionExperience.ExperienceId, ScopeId, new DecisionDraft
                {
                    Summary = emojiObjective,
                    Rationale = emojiObjective
                }, CancellationToken.None);
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var childPageOne = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, decisionExperience.ExperienceId, "decisions",
                    Limit: 50)), CancellationToken.None);
        AssertSuccess(childPageOne);
        Assert.Single(childPageOne.Result!.Value.GetProperty("items").EnumerateArray());
        var childToken = childPageOne.Result!.Value.GetProperty("continuationToken").GetString();
        Assert.NotNull(childToken);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(childPageOne, ContractJson.Options).Length
            <= Protocol.MaxResultBytes);
        var childPageTwo = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, decisionExperience.ExperienceId, "decisions",
                    Limit: 50, ContinuationToken: childToken)), CancellationToken.None);
        AssertSuccess(childPageTwo);
        Assert.Single(childPageTwo.Result!.Value.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,
            childPageTwo.Result!.Value.GetProperty("continuationToken").ValueKind);
        Assert.NotEqual(
            childPageOne.Result!.Value.GetProperty("items").EnumerateArray().Single()
                .GetProperty("decisionId").GetString(),
            childPageTwo.Result!.Value.GetProperty("items").EnumerateArray().Single()
                .GetProperty("decisionId").GetString());
    }

    [Fact]
    public async Task DeletionPropagationAndIdempotencyWorkThroughIpc()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("delete-entity", ScopeId);
        await fixture.InsertArtifactAsync("delete-artifact", ScopeId);
        const string taskId = "delete-task-1";
        var experience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = taskId,
            SessionId = "delete-session",
            ScopeId = ScopeId,
            Objective = "DELETE_OBJECTIVE_MARKER",
            ExecutionSummary = "DELETE_EXECUTION_MARKER",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "delete-attempt-1",
            Decisions = [new DecisionDraft { Summary = "DELETE_DECISION_MARKER" }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = ScopeId,
                    Text = "DELETE_FOLLOWUP_MARKER",
                    Priority = "normal",
                    State = FollowUpState.Open
                }
            ],
            EntityIds = ["delete-entity"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "delete-artifact",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        });
        var ownedFollowUp = experience.FollowUps[0];
        var ownedFollowUpVersion = ExperiencePolicy.ComputeFollowUpVersion(ownedFollowUp);
        await fixture.InsertMemoryRowAsync("delete-memory-task", ScopeId, "task_outcome", taskId,
            "DELETE_MEMORY_TASK_MARKER");
        await fixture.InsertMemoryRowAsync("delete-memory-experience", ScopeId, "task_outcome",
            experience.ExperienceId, "DELETE_MEMORY_EXPERIENCE_MARKER");
        await fixture.InsertMemoryRowAsync("delete-memory-other-kind", ScopeId, "user_explicit",
            taskId, "DELETE_MEMORY_OTHER_KIND_MARKER");
        await fixture.InsertMemoryRowAsync("delete-memory-other-scope", "scope-b", "task_outcome",
            taskId, "DELETE_MEMORY_OTHER_SCOPE_MARKER");
        await fixture.InsertProactiveFollowUpAsync("delete-proactive", ScopeId, "DELETE_PROACTIVE_MARKER");
        var otherScope = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "delete-task-other-scope",
            ScopeId = "scope-b",
            Objective = "DELETE_OTHER_SCOPE_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "delete-other-scope-attempt"
        });

        var deleteRequest = new ExperienceDeleteRequest(
            ScopeId, experience.ExperienceId, "ipc-del-1", "user_request");
        var deleted = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete, deleteRequest), CancellationToken.None);
        AssertSuccess(deleted);
        var result = deleted.Result!.Value;
        Assert.Equal(
            new[]
            {
                "alreadyDeleted", "experienceId", "outcome", "scopeId", "taskId", "tombstoneId"
            },
            result.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
        Assert.Equal(experience.ExperienceId, result.GetProperty("experienceId").GetString());
        Assert.Equal(ScopeId, result.GetProperty("scopeId").GetString());
        Assert.Equal(taskId, result.GetProperty("taskId").GetString());
        Assert.Equal("partial", result.GetProperty("outcome").GetString());
        Assert.Equal("experience.delete:ipc-del-1", result.GetProperty("tombstoneId").GetString());
        Assert.False(result.GetProperty("alreadyDeleted").GetBoolean());

        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM ExperienceDecisions WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM ExperienceEntities WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM ExperienceArtifacts WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("1", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM Artifacts WHERE artifact_id='delete-artifact';"));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM TaskExperiences WHERE experience_id=$id AND status<>'deleted';",
            ("$id", experience.ExperienceId)));
        Assert.Equal("", await fixture.ScalarAsync(
            "SELECT objective FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("source_deleted", await fixture.MemorySourceStateAsync("delete-memory-task"));
        Assert.Equal("source_deleted", await fixture.MemorySourceStateAsync("delete-memory-experience"));
        Assert.Equal("active", await fixture.MemorySourceStateAsync("delete-memory-other-kind"));
        Assert.Equal("active", await fixture.MemorySourceStateAsync("delete-memory-other-scope"));
        Assert.Equal("1", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM FollowUps WHERE follow_up_id='delete-proactive';"));

        var deleteAudits = await fixture.AuditRowsAsync("experience.deleted");
        var audit = Assert.Single(deleteAudits);
        Assert.Equal("experience.delete:ipc-del-1", audit.EventKey);
        AssertSanitizedJson(audit.DetailsJson, "DELETE_OBJECTIVE_MARKER",
            "DELETE_EXECUTION_MARKER", "DELETE_DECISION_MARKER", "DELETE_FOLLOWUP_MARKER",
            "delete-entity", "delete-artifact");
        Assert.Equal(0L, await fixture.ForeignKeyViolationCountAsync());

        // Same operation ID and params replays the prior result without duplicate audit.
        var replayed = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete, deleteRequest), CancellationToken.None);
        AssertSuccess(replayed);
        Assert.True(replayed.Result!.Value.GetProperty("alreadyDeleted").GetBoolean());
        Assert.Equal("experience.delete:ipc-del-1",
            replayed.Result!.Value.GetProperty("tombstoneId").GetString());
        Assert.Single(await fixture.AuditRowsAsync("experience.deleted"));

        // Same operation ID with different params returns operation_id_conflict and one conflict audit.
        var conflictRequest = deleteRequest with { ReasonCode = "cleanup" };
        var conflict = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete, conflictRequest), CancellationToken.None);
        AssertError(conflict, Protocol.OperationIdConflict);
        var conflictAudits = await fixture.AuditRowsAsync("experience.delete_conflict");
        var conflictAudit = Assert.Single(conflictAudits);
        Assert.StartsWith("experience.delete_conflict:ipc-del-1:", conflictAudit.EventKey);
        AssertSanitizedJson(conflictAudit.DetailsJson, "DELETE_OBJECTIVE_MARKER",
            "DELETE_EXECUTION_MARKER", "DELETE_FOLLOWUP_MARKER", "user_request", "cleanup");
        var repeatedConflict = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete, conflictRequest), CancellationToken.None);
        AssertError(repeatedConflict, Protocol.OperationIdConflict);
        Assert.Single(await fixture.AuditRowsAsync("experience.delete_conflict"));

        // Fresh delete of already-deleted or unknown experience is not_found.
        var freshDelete = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete,
                new ExperienceDeleteRequest(ScopeId, experience.ExperienceId, "ipc-del-2", "user_request")),
            CancellationToken.None);
        AssertError(freshDelete, Protocol.NotFound);
        var unknownDelete = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceDelete,
                new ExperienceDeleteRequest(ScopeId, "missing-experience", "ipc-del-3", "user_request")),
            CancellationToken.None);
        AssertError(unknownDelete, Protocol.NotFound);

        // Deleted experience and its owned children are invisible to reads/mutations.
        var listed = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList, new ExperienceListRequest(ScopeId)),
            CancellationToken.None);
        AssertSuccess(listed);
        Assert.DoesNotContain(listed.Result!.Value.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("experienceId").GetString() == experience.ExperienceId);
        foreach (var section in new[] { "overview", "objective", "summaries", "decisions",
                     "followups", "entities", "artifacts" })
        {
            var get = await fixture.Handler.HandleAsync(
                Request(Protocol.ExperienceGet,
                    new ExperienceGetRequest(ScopeId, experience.ExperienceId, section)),
                CancellationToken.None);
            AssertError(get, Protocol.NotFound);
        }

        var correctDeleted = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceCorrect, new ExperienceCorrectRequest(
                ScopeId, experience.ExperienceId, "ipc-del-correct", experience.ContentHash,
                "user_correction", "DELETE_CORRECT_MARKER", null, null)),
            CancellationToken.None);
        AssertError(correctDeleted, Protocol.NotFound);

        var listDeletedFollowUps = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId)),
            CancellationToken.None);
        AssertError(listDeletedFollowUps, Protocol.NotFound);

        var updateDeletedFollowUp = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, ownedFollowUp.FollowUpId, "ipc-del-fu", ownedFollowUpVersion, "edit",
                "DELETE_FOLLOWUP_UPDATE_MARKER", null, "normal", "open")),
            CancellationToken.None);
        AssertError(updateDeletedFollowUp, Protocol.NotFound);

        // Proactive follow-ups survive deletion and remain updatable.
        var followUpsAfterDelete = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId)),
            CancellationToken.None);
        AssertSuccess(followUpsAfterDelete);
        var remaining = followUpsAfterDelete.Result!.Value.GetProperty("items").EnumerateArray().ToArray();
        var proactive = Assert.Single(remaining);
        Assert.Equal("delete-proactive", proactive.GetProperty("followUpId").GetString());
        var proactiveUpdated = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpUpdate, new FollowUpUpdateRequest(
                ScopeId, "delete-proactive", "ipc-del-proactive", proactive.GetProperty("version").GetString()!,
                "accept", "DELETE_PROACTIVE_MARKER", null, "normal", "accepted")),
            CancellationToken.None);
        AssertSuccess(proactiveUpdated);
        Assert.Equal("accepted", proactiveUpdated.Result!.Value.GetProperty("state").GetString());
        Assert.Equal("owner", proactiveUpdated.Result!.Value.GetProperty("decidedBy").GetString());

        // Other stored scope remains untouched.
        var otherScopeStillExists = await fixture.ScalarAsync(
            "SELECT status FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", otherScope.ExperienceId));
        Assert.Equal("active", otherScopeStillExists);

        fixture.AssertLogsDoNotContain("DELETE_OBJECTIVE_MARKER", "DELETE_FOLLOWUP_MARKER",
            "DELETE_EXECUTION_MARKER", "DELETE_DECISION_MARKER");
    }

    [Fact]
    public async Task UnexpectedStoreFailureReturnsSanitizedStorageErrorWithoutContent()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        var failing = new FailingExperienceStore(fixture.Store, "STORE_FAILURE_MARKER secret /path/file");
        var logger = new RecordingLogger<RuntimeRequestHandler>();
        var handler = fixture.CreateHandler(failing, logger);

        var response = await handler.HandleAsync(
            Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, "exp-1", "overview")), CancellationToken.None);
        AssertError(response, "storage_error");
        Assert.Equal("Request could not be completed.", response.Error!.Message);
        AssertSanitizedError(response, "STORE_FAILURE_MARKER", "secret", "/path/file");
        Assert.Contains(logger.Entries, entry => entry.Contains("IOException", StringComparison.Ordinal));
        Assert.All(logger.Entries, entry =>
        {
            Assert.DoesNotContain("STORE_FAILURE_MARKER", entry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", entry, StringComparison.Ordinal);
            Assert.DoesNotContain("/path/file", entry, StringComparison.Ordinal);
        });

        var malformed = await handler.HandleAsync(
            RawRequest(Protocol.ExperienceList,
                """{"scopeId":"local-user","unexpected":"MALFORMED_SECRET_MARKER"}"""),
            CancellationToken.None);
        AssertError(malformed, "invalid_request");
        AssertSanitizedError(malformed, "MALFORMED_SECRET_MARKER");
        Assert.All(logger.Entries, entry =>
            Assert.DoesNotContain("MALFORMED_SECRET_MARKER", entry, StringComparison.Ordinal));
    }

    [Fact]
    public async Task NamedPipeTransportPreservesBudgetedPagesAndSanitizedOversizeErrors()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.InsertEntityAsync("pipe-budget-entity", ScopeId);
        var emojiObjective = string.Concat(Enumerable.Repeat("\U0001F600", 1024));
        for (var index = 0; index < 5; index++)
        {
            await fixture.RecordExperienceAsync(new ExperienceDraft
            {
                TaskId = $"pipe-budget-task-{index}",
                ScopeId = ScopeId,
                Objective = emojiObjective,
                Outcome = ExperienceOutcome.Succeeded,
                Importance = 50,
                AttemptId = $"pipe-budget-attempt-{index}",
                EntityIds = ["pipe-budget-entity"]
            });
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        var oversized = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "pipe-oversized-task",
            ScopeId = ScopeId,
            Objective = string.Concat(Enumerable.Repeat("\U0001F600", 4096)),
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "pipe-oversized-attempt"
        });

        var pipeName = "rio-stage4-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServer(
            fixture.Handler,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NamedPipeServer>.Instance,
            pipeName);
        await server.StartAsync(CancellationToken.None);
        try
        {
            var client = new NamedPipeClient(pipeName);
            var get = await client.SendAsync(
                Request(Protocol.ExperienceGet,
                    new ExperienceGetRequest(ScopeId, oversized.ExperienceId, "objective")),
                CancellationToken.None);
            AssertError(get, Protocol.ResultTooLarge);
            Assert.NotEqual("internal_error", get.Error!.Code);
            Assert.DoesNotContain("\U0001F600", get.Error.Message, StringComparison.Ordinal);

            string? token = null;
            var seen = 0;
            var pages = 0;
            do
            {
                var response = await client.SendAsync(
                    Request(Protocol.ExperienceList,
                        new ExperienceListRequest(ScopeId,
                            EntityId: "pipe-budget-entity", Limit: 200, ContinuationToken: token)),
                    CancellationToken.None);
                AssertSuccess(response);
                Assert.NotEqual("internal_error", response.Error?.Code);
                var items = response.Result!.Value.GetProperty("items").EnumerateArray().ToArray();
                Assert.NotEmpty(items);
                Assert.True(items.Length <= 2);
                seen += items.Length;
                token = response.Result!.Value.GetProperty("continuationToken").GetString();
                pages++;
                if (pages > 10)
                {
                    throw new InvalidOperationException("Pipe pagination did not terminate.");
                }
            }
            while (token is not null);

            Assert.Equal(5, seen);
            Assert.Equal(3, pages);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest()
    {
        await using var fixture = await Fixture.CreateAsync(enabled: true);
        await fixture.InitializeScopeAsync();
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", ScopeId);
        await fixture.InsertEntityAsync("entity-b", ScopeId);
        await fixture.InsertArtifactAsync("artifact-a", ScopeId);
        await fixture.InsertArtifactAsync("artifact-b", ScopeId);

        var experience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "token-auth-task",
            SessionId = "token-auth-session",
            ScopeId = ScopeId,
            Objective = "TOKEN_AUTH_OBJECTIVE",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "token-auth-attempt",
            StartedUtc = BaseTime.AddMinutes(-3),
            CompletedUtc = BaseTime.AddMinutes(-2),
            Decisions =
            [
                new DecisionDraft { Summary = "TOKEN_AUTH_DECISION_ONE" },
                new DecisionDraft { Summary = "TOKEN_AUTH_DECISION_TWO" }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = ScopeId,
                    Text = "TOKEN_AUTH_FOLLOWUP_ONE",
                    Priority = "normal",
                    State = FollowUpState.Open
                },
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = ScopeId,
                    Text = "TOKEN_AUTH_FOLLOWUP_TWO",
                    Priority = "normal",
                    State = FollowUpState.Open
                }
            ],
            EntityIds = ["entity-a", "entity-b"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Referenced
                },
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-b",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        });
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var otherExperience = await fixture.RecordExperienceAsync(new ExperienceDraft
        {
            TaskId = "token-auth-second-task",
            ScopeId = ScopeId,
            Objective = "TOKEN_AUTH_SECOND_OBJECTIVE",
            Outcome = ExperienceOutcome.Failed,
            Importance = 50,
            AttemptId = "token-auth-second-attempt"
        });

        async Task<string> GetTokenAsync(IpcRequestEnvelope request)
        {
            var response = await fixture.Handler.HandleAsync(request, CancellationToken.None);
            AssertSuccess(response);
            var token = response.Result!.Value.GetProperty("continuationToken").GetString();
            Assert.NotNull(token);
            Assert.Matches("^[A-Za-z0-9_-]{1,512}$", token);
            return token!;
        }

        async Task AssertInvalidAsync(IpcRequestEnvelope request)
        {
            var response = await fixture.Handler.HandleAsync(request, CancellationToken.None);
            AssertError(response, "invalid_request");
            AssertSanitizedError(response, "continuationToken");
        }

        var listToken = await GetTokenAsync(Request(Protocol.ExperienceList,
            new ExperienceListRequest(ScopeId, Limit: 1)));
        var listNext = await fixture.Handler.HandleAsync(
            Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, Limit: 1, ContinuationToken: listToken)),
            CancellationToken.None);
        AssertSuccess(listNext);
        Assert.Single(listNext.Result!.Value.GetProperty("items").EnumerateArray());

        var followUpListToken = await GetTokenAsync(Request(Protocol.FollowUpList,
            new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId,
                State: "open", Limit: 1)));
        var followUpListNext = await fixture.Handler.HandleAsync(
            Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId,
                    State: "open", Limit: 1, ContinuationToken: followUpListToken)),
            CancellationToken.None);
        AssertSuccess(followUpListNext);
        Assert.Single(followUpListNext.Result!.Value.GetProperty("items").EnumerateArray());

        var childTokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in new[] { "decisions", "followups", "entities", "artifacts" })
        {
            var token = await GetTokenAsync(Request(Protocol.ExperienceGet,
                new ExperienceGetRequest(ScopeId, experience.ExperienceId, section, Limit: 1)));
            childTokens[section] = token;
            var next = await fixture.Handler.HandleAsync(
                Request(Protocol.ExperienceGet,
                    new ExperienceGetRequest(ScopeId, experience.ExperienceId, section,
                        Limit: 1, ContinuationToken: token)),
                CancellationToken.None);
            AssertSuccess(next);
            Assert.Single(next.Result!.Value.GetProperty("items").EnumerateArray());
        }

        // Each family rejects mutated tokens on its own endpoint.
        foreach (var mutated in new[]
                 {
                     WithModifiedOffset(listToken, "2"),
                     WithModifiedTag(listToken, "rio.experience.decisions.v1"),
                     WithModifiedBinding(listToken, new string('0', 64)),
                     WithModifiedMac(listToken),
                     listToken[..^1],
                     "bad token!",
                     listToken + "="
                 })
        {
            await AssertInvalidAsync(Request(Protocol.ExperienceList,
                new ExperienceListRequest(ScopeId, Limit: 1, ContinuationToken: mutated)));
        }

        foreach (var mutated in new[]
                 {
                     WithModifiedOffset(followUpListToken, "2"),
                     WithModifiedTag(followUpListToken, "rio.experience.followups.v1"),
                     WithModifiedBinding(followUpListToken, new string('0', 64)),
                     WithModifiedMac(followUpListToken),
                     followUpListToken[..^1],
                     "bad token!",
                     followUpListToken + "="
                 })
        {
            await AssertInvalidAsync(Request(Protocol.FollowUpList,
                new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId,
                    State: "open", Limit: 1, ContinuationToken: mutated)));
        }

        foreach (var section in new[] { "decisions", "followups", "entities", "artifacts" })
        {
            var token = childTokens[section];
            foreach (var mutated in new[]
                     {
                         WithModifiedOffset(token, "2"),
                         WithModifiedTag(token, "rio.experience.search.v1"),
                         WithModifiedBinding(token, new string('0', 64)),
                         WithModifiedMac(token),
                         token[..^1],
                         "bad token!",
                         token + "="
                     })
            {
                await AssertInvalidAsync(Request(Protocol.ExperienceGet,
                    new ExperienceGetRequest(ScopeId, experience.ExperienceId, section,
                        Limit: 1, ContinuationToken: mutated)));
            }
        }

        // Cross-filter, cross-experience, cross-section and cross-family reuse.
        await AssertInvalidAsync(Request(Protocol.ExperienceList,
            new ExperienceListRequest(ScopeId, Outcome: "succeeded", Limit: 1,
                ContinuationToken: listToken)));
        await AssertInvalidAsync(Request(Protocol.FollowUpList,
            new FollowUpListRequest(ScopeId, State: "open", Limit: 1,
                ContinuationToken: followUpListToken)));
        await AssertInvalidAsync(Request(Protocol.ExperienceGet,
            new ExperienceGetRequest(ScopeId, otherExperience.ExperienceId, "decisions",
                Limit: 1, ContinuationToken: childTokens["decisions"])));
        await AssertInvalidAsync(Request(Protocol.ExperienceGet,
            new ExperienceGetRequest(ScopeId, experience.ExperienceId, "entities",
                Limit: 1, ContinuationToken: childTokens["decisions"])));
        await AssertInvalidAsync(Request(Protocol.FollowUpList,
            new FollowUpListRequest(ScopeId, Limit: 1, ContinuationToken: listToken)));
        await AssertInvalidAsync(Request(Protocol.ExperienceList,
            new ExperienceListRequest(ScopeId, Limit: 1,
                ContinuationToken: followUpListToken)));
        await AssertInvalidAsync(Request(Protocol.FollowUpList,
            new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId,
                State: "open", Limit: 1, ContinuationToken: childTokens["followups"])));
        await AssertInvalidAsync(Request(Protocol.ExperienceGet,
            new ExperienceGetRequest(ScopeId, experience.ExperienceId, "followups",
                Limit: 1, ContinuationToken: followUpListToken)));

        // Restarting the runtime/store instance generates a fresh in-memory key; old tokens fail.
        var restartedHandler = await fixture.CreateRestartedHandlerAsync();
        foreach (var request in new[]
                 {
                     Request(Protocol.ExperienceList,
                         new ExperienceListRequest(ScopeId, Limit: 1,
                             ContinuationToken: listToken)),
                     Request(Protocol.FollowUpList,
                         new FollowUpListRequest(ScopeId, ExperienceId: experience.ExperienceId,
                             State: "open", Limit: 1, ContinuationToken: followUpListToken)),
                     Request(Protocol.ExperienceGet,
                         new ExperienceGetRequest(ScopeId, experience.ExperienceId, "decisions",
                             Limit: 1, ContinuationToken: childTokens["decisions"]))
                 })
        {
            var response = await restartedHandler.HandleAsync(request, CancellationToken.None);
            AssertError(response, "invalid_request");
            AssertSanitizedError(response, "continuationToken");
        }
    }

    private static IpcRequestEnvelope Request<T>(
        string operation,
        T payload,
        int protocolVersion = Protocol.Version) =>
        new(protocolVersion,
            Guid.NewGuid().ToString("N"),
            operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options),
            DateTimeOffset.UtcNow.AddSeconds(5));

    private static IpcRequestEnvelope RawRequest(
        string operation,
        string payloadJson,
        int protocolVersion = Protocol.Version) =>
        new(protocolVersion,
            Guid.NewGuid().ToString("N"),
            operation,
            JsonDocument.Parse(payloadJson).RootElement.Clone(),
            DateTimeOffset.UtcNow.AddSeconds(5));

    private static string[] Operations(JsonElement result) =>
        result.GetProperty("supportedOperations").EnumerateArray()
            .Select(item => item.GetString()!).ToArray();

    private static void AssertSuccess(IpcResponseEnvelope response)
    {
        Assert.True(response.Status == "ok",
            $"Expected ok but received {response.Status} ({response.Error?.Code}: {response.Error?.Message}).");
        Assert.Null(response.Error);
        Assert.NotNull(response.Result);
    }

    private static void AssertError(
        IpcResponseEnvelope response,
        string code,
        int expectedVersion = Protocol.Version)
    {
        Assert.Equal("error", response.Status);
        Assert.Null(response.Result);
        Assert.NotNull(response.Error);
        Assert.Equal(code, response.Error!.Code);
        Assert.Equal(expectedVersion, response.ProtocolVersion);
    }

    private static void AssertSanitizedError(
        IpcResponseEnvelope response,
        params string[] forbidden)
    {
        var message = response.Error?.Message ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(message));
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(value, message, StringComparison.Ordinal);
        }
    }

    private static void AssertSanitizedJson(string json, params string[] forbidden)
    {
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(value, json, StringComparison.Ordinal);
        }
    }

    private static void AssertNoMarkers(JsonElement element, params string[] markers)
    {
        var raw = element.GetRawText();
        foreach (var marker in markers)
        {
            Assert.DoesNotContain(marker, raw, StringComparison.Ordinal);
        }
    }

    private static string FlipToken(string token) => WithModifiedOffset(token, "999");

    private static string WithModifiedOffset(string token, string offset) =>
        ModifyTokenPayload(token, parts =>
        {
            parts[^1] = offset;
            return parts;
        });

    private static string WithModifiedTag(string token, string tag) =>
        ModifyTokenPayload(token, parts =>
        {
            parts[1] = tag;
            return parts;
        });

    private static string WithModifiedBinding(string token, string binding) =>
        ModifyTokenPayload(token, parts =>
        {
            parts[2] = binding;
            return parts;
        });

    private static string WithModifiedMac(string token)
    {
        var bytes = DecodeBase64Url(token);
        bytes[^1] ^= 0x01;
        return EncodeBase64Url(bytes);
    }

    private static string ModifyTokenPayload(string token, Func<string[], string[]> modify)
    {
        const int macLength = 32;
        var bytes = DecodeBase64Url(token);
        Assert.True(bytes.Length > macLength);
        var payload = System.Text.Encoding.UTF8.GetString(bytes, 0, bytes.Length - macLength);
        var parts = payload.Split('\n');
        Assert.Equal(4, parts.Length);
        var modifiedPayload = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', modify(parts)));
        var mac = bytes[^macLength..];
        var wire = new byte[modifiedPayload.Length + mac.Length];
        modifiedPayload.CopyTo(wire, 0);
        mac.CopyTo(wire, modifiedPayload.Length);
        return EncodeBase64Url(wire);
    }

    private static byte[] DecodeBase64Url(string token)
    {
        var normalized = token.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');
        return Convert.FromBase64String(normalized);
    }

    private static string EncodeBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string ExpectedContentHash(
        string objective,
        ExperienceOutcome outcome,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary)
    {
        var builder = new System.Text.StringBuilder("experience-content-v1;");
        AppendPart(builder, objective);
        AppendPart(builder, ExperiencePolicy.ToWire(outcome));
        AppendPart(builder, executionSummary);
        AppendPart(builder, outcomeSummary);
        AppendPart(builder, decisionSummary);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static void AppendPart(System.Text.StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-:");
            return;
        }

        builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(':')
            .Append(value);
    }

    private sealed record AuditRow(string EventKey, string DetailsJson);

    private sealed class MutableClock(DateTimeOffset initial) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = initial;

        public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> Entries
        {
            get
            {
                lock (_entries)
                {
                    return _entries.ToArray();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            if (exception is not null)
            {
                line += " " + exception.GetType().Name + ": " + exception.Message;
            }

            lock (_entries)
            {
                _entries.Add(line);
            }
        }
    }

    private sealed class NullProvider : IModelProvider
    {
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

        public Task<ModelGeneration> GenerateAsync(
            ModelRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(ModelGeneration.Failure("unused", "unused"));
    }

    private class ProbeExperienceStore(IExperienceStore inner) : IExperienceStore
    {
        public int Calls { get; protected set; }

        public virtual Task<TaskExperience> RecordAsync(
            ExperienceDraft draft, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.RecordAsync(draft, cancellationToken);
        }

        public virtual Task<TaskExperience?> FindByTaskAsync(
            string taskId, string scopeId, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.FindByTaskAsync(taskId, scopeId, cancellationToken);
        }

        public virtual Task<TaskExperience?> GetAsync(
            string experienceId, string scopeId, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetAsync(experienceId, scopeId, cancellationToken);
        }

        public virtual Task<IReadOnlyList<TaskExperience>> FindSimilarAsync(
            string objectiveHash, string scopeId, int limit, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.FindSimilarAsync(objectiveHash, scopeId, limit, cancellationToken);
        }

        public virtual Task<ExperienceDecision> AddDecisionAsync(
            string experienceId, string scopeId, DecisionDraft draft, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.AddDecisionAsync(experienceId, scopeId, draft, cancellationToken);
        }

        public virtual Task<FollowUp> AddFollowUpAsync(
            string experienceId, string scopeId, FollowUpDraft draft, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.AddFollowUpAsync(experienceId, scopeId, draft, cancellationToken);
        }

        public virtual Task<ExperiencePage> SearchAsync(
            ExperienceQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.SearchAsync(query, cancellationToken);
        }

        public virtual Task<ExperiencePage> SearchBoundedAsync(
            ExperienceQuery query,
            PageItemSelector<ExperienceHit> selectCount,
            CancellationToken cancellationToken)
        {
            Calls++;
            return inner.SearchBoundedAsync(query, selectCount, cancellationToken);
        }

        public virtual Task<TaskExperience?> GetBaseAsync(
            string experienceId, string scopeId, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetBaseAsync(experienceId, scopeId, cancellationToken);
        }

        public virtual Task<ExperienceDecisionPage> GetDecisionPageAsync(
            string experienceId, string scopeId, int limit, string? continuationToken,
            PageItemSelector<ExperienceDecision> selectCount, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetDecisionPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);
        }

        public virtual Task<ExperienceFollowUpPage> GetFollowUpPageAsync(
            string experienceId, string scopeId, int limit, string? continuationToken,
            PageItemSelector<FollowUp> selectCount, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetFollowUpPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);
        }

        public virtual Task<ExperienceEntityLinkPage> GetEntityLinkPageAsync(
            string experienceId, string scopeId, int limit, string? continuationToken,
            PageItemSelector<ExperienceEntityLink> selectCount, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetEntityLinkPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);
        }

        public virtual Task<ExperienceArtifactLinkPage> GetArtifactLinkPageAsync(
            string experienceId, string scopeId, int limit, string? continuationToken,
            PageItemSelector<ExperienceArtifactLink> selectCount, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.GetArtifactLinkPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);
        }

        public virtual Task<FollowUpPage> ListFollowUpsAsync(
            FollowUpQuery query,
            PageItemSelector<FollowUp> selectCount,
            CancellationToken cancellationToken)
        {
            Calls++;
            return inner.ListFollowUpsAsync(query, selectCount, cancellationToken);
        }

        public virtual Task<ExperienceCorrectionResult> CorrectAsync(
            string experienceId, string scopeId, string operationId, string expectedContentHash,
            string reasonCode, string? executionSummary, string? outcomeSummary,
            string? decisionSummary, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.CorrectAsync(experienceId, scopeId, operationId, expectedContentHash,
                reasonCode, executionSummary, outcomeSummary, decisionSummary, cancellationToken);
        }

        public virtual Task<FollowUp> UpdateFollowUpAsync(
            string scopeId, string followUpId, string operationId, string expectedVersion,
            string reasonCode, string text, DateTimeOffset? dueUtc, string priority,
            FollowUpState state, CancellationToken cancellationToken)
        {
            Calls++;
            return inner.UpdateFollowUpAsync(scopeId, followUpId, operationId, expectedVersion,
                reasonCode, text, dueUtc, priority, state, cancellationToken);
        }

        public virtual Task<ExperienceDeletionResult> DeleteAsync(
            string experienceId, string scopeId, string operationId, string reasonCode,
            CancellationToken cancellationToken)
        {
            Calls++;
            return inner.DeleteAsync(experienceId, scopeId, operationId, reasonCode, cancellationToken);
        }
    }

    private sealed class FailingExperienceStore(IExperienceStore inner, string message)
        : ProbeExperienceStore(inner)
    {
        public override Task<TaskExperience?> GetBaseAsync(
            string experienceId, string scopeId, CancellationToken cancellationToken)
        {
            Calls++;
            throw new IOException(message);
        }
    }

    private sealed class ScriptedModelProvider : IModelProvider
    {
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

        public Task<ModelGeneration> GenerateAsync(
            ModelRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(ModelGeneration.Failure("unused", "unused"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            string directory,
            string databasePath,
            SqliteDatabase database,
            MutableClock clock,
            IncrementingIdGenerator ids,
            SqliteTaskRepository repository,
            SqliteExperienceStore store,
            ExperienceRuntimeOptions options,
            RecordingLogger<RuntimeRequestHandler> logger,
            RuntimeRequestHandler handler)
        {
            Directory = directory;
            DatabasePath = databasePath;
            Database = database;
            Clock = clock;
            Ids = ids;
            Repository = repository;
            Store = store;
            Options = options;
            Logger = logger;
            Handler = handler;
        }

        public string Directory { get; }

        public string DatabasePath { get; }

        public SqliteDatabase Database { get; }

        public MutableClock Clock { get; }

        public IncrementingIdGenerator Ids { get; }

        public SqliteTaskRepository Repository { get; }

        public SqliteExperienceStore Store { get; }

        public ExperienceRuntimeOptions Options { get; }

        public RecordingLogger<RuntimeRequestHandler> Logger { get; }

        public RuntimeRequestHandler Handler { get; }

        public static async Task<Fixture> CreateAsync(
            bool enabled = true,
            string scopeId = ScopeId)
        {
            var directory = Path.Combine(
                Path.GetTempPath(), $"rio-experience-stage4-ipc-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var clock = new MutableClock(BaseTime);
            var ids = new IncrementingIdGenerator("s4exp");
            var repository = new SqliteTaskRepository(database, clock);
            var store = new SqliteExperienceStore(database, clock, ids);
            var options = new ExperienceRuntimeOptions { Enabled = enabled, ScopeId = scopeId };
            var logger = new RecordingLogger<RuntimeRequestHandler>();
            var handler = new RuntimeRequestHandler(
                repository,
                new ScriptedModelProvider(),
                logger,
                experienceStore: store,
                experienceOptions: options);
            return new Fixture(
                directory, databasePath, database, clock, ids, repository, store,
                options, logger, handler);
        }

        public RuntimeRequestHandler CreateHandler(
            IExperienceStore store,
            RecordingLogger<RuntimeRequestHandler>? logger = null) =>
            new(Repository,
                new ScriptedModelProvider(),
                logger ?? Logger,
                experienceStore: store,
                experienceOptions: Options);

        public async Task<RuntimeRequestHandler> CreateRestartedHandlerAsync()
        {
            var database = new SqliteDatabase(DatabasePath);
            await database.InitializeAsync(CancellationToken.None);
            var store = new SqliteExperienceStore(database, Clock, Ids);
            return CreateHandler(store);
        }

        public Task InitializeScopeAsync() => EnsureScopeAsync(ScopeId);

        public Task EnsureScopeAsync(string scopeId) => ExecuteAsync("""
            INSERT OR IGNORE INTO MemoryScopes(
                scope_id, scope_kind, name, parent_scope_id, created_utc)
            VALUES ($id, 'user', $name, NULL, $now);
            """, ("$id", scopeId), ("$name", scopeId),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)));

        public Task InsertEntityAsync(string entityId, string scopeId) => ExecuteAsync("""
            INSERT OR IGNORE INTO MemoryEntities(entity_id, scope_id, canonical_name, entity_kind, aliases_json)
            VALUES ($id, $scope, $name, 'topic', NULL);
            """, ("$id", entityId), ("$scope", scopeId), ("$name", entityId));

        public Task InsertArtifactAsync(string artifactId, string scopeId) => ExecuteAsync("""
            INSERT OR IGNORE INTO Artifacts(
                artifact_id, display_name, canonical_uri, uri_kind, created_utc, scope_id,
                provenance, sensitivity, retention_class, status, existence_state, source_trust)
            VALUES (
                $id, $name, $uri, 'virtual', $now, $scope,
                'referenced', 'normal', 'long', 'active', 'unverified', 'trusted_user');
            """, ("$id", artifactId), ("$name", artifactId),
            ("$uri", "virtual://" + artifactId),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)), ("$scope", scopeId));

        public Task InsertMemoryRowAsync(
            string memoryId,
            string scopeId,
            string sourceKind,
            string? sourceRef,
            string content) => ExecuteAsync("""
            INSERT INTO MemoryItems(
                memory_id, scope_id, category, content, importance, confidence, sensitivity,
                epistemic_class, status, source_state, created_utc, updated_utc, retention_class,
                source_kind, source_ref, source_trust, extraction_method, policy_version,
                content_hash)
            VALUES (
                $id, $scope, 'episodic', $content, 50, 80, 'normal',
                'verified_task_outcome', 'active', 'active', $now, $now, 'long',
                $sourceKind, $sourceRef, 'system', 'deterministic', 'm1b-v1', $hash);
            """, ("$id", memoryId), ("$scope", scopeId), ("$content", content),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)), ("$sourceKind", sourceKind),
            ("$sourceRef", sourceRef), ("$hash", ExperiencePolicy.Hash(content)));

        public Task InsertProactiveFollowUpAsync(
            string followUpId,
            string scopeId,
            string text) => ExecuteAsync("""
            INSERT INTO FollowUps(
                follow_up_id, experience_id, source_kind, source_ref, scope_id, text, due_utc,
                priority, state, created_utc, updated_utc, decided_by)
            VALUES ($id, NULL, 'user', NULL, $scope, $text, NULL, 'normal', 'open', $now, $now,
                NULL);
            """, ("$id", followUpId), ("$scope", scopeId), ("$text", text),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)));

        public async Task<TaskExperience> RecordExperienceAsync(ExperienceDraft draft)
        {
            await EnsureScopeAsync(draft.ScopeId);
            return await Store.RecordAsync(draft, CancellationToken.None);
        }

        public async Task<TaskExperience> RecordRichExperienceAsync(string taskId)
        {
            await EnsureScopeAsync(ScopeId);
            await InsertEntityAsync("entity-a", ScopeId);
            await InsertArtifactAsync("artifact-a", ScopeId);
            return await Store.RecordAsync(new ExperienceDraft
            {
                TaskId = taskId,
                SessionId = "rich-session",
                ScopeId = ScopeId,
                Objective = "CORRECT_OBJECTIVE_MARKER",
                ExecutionSummary = "CORRECT_OLD_EXECUTION_MARKER",
                OutcomeSummary = "CORRECT_OLD_OUTCOME_MARKER",
                DecisionSummary = "CORRECT_OLD_DECISION_MARKER",
                Outcome = ExperienceOutcome.Partial,
                Importance = 77,
                Sensitivity = ExperienceSensitivity.Personal,
                RetentionClass = ExperienceRetentionClass.Long,
                SourceTrust = ExperienceSourceTrust.TrustedUser,
                PolicyVersion = "m1b-v1",
                StartedUtc = BaseTime.AddMinutes(-5),
                CompletedUtc = BaseTime.AddMinutes(-1),
                LastVerifiedUtc = BaseTime.AddMinutes(-3),
                DerivedStale = true,
                AttemptId = taskId + "-attempt",
                Decisions =
                [
                    new DecisionDraft { Summary = "CORRECT_DECISION_CHILD_MARKER" }
                ],
                FollowUps =
                [
                    new FollowUpDraft
                    {
                        SourceKind = FollowUpSourceKind.Experience,
                        ScopeId = ScopeId,
                        Text = "CORRECT_FOLLOWUP_MARKER",
                        Priority = "CORRECT_PRIORITY_MARKER",
                        State = FollowUpState.Open
                    }
                ],
                EntityIds = ["entity-a"],
                Artifacts =
                [
                    new ExperienceArtifactLinkDraft
                    {
                        ArtifactId = "artifact-a",
                        Role = ExperienceArtifactRole.Referenced
                    }
                ]
            }, CancellationToken.None);
        }

        public async Task<JsonElement> GetSectionAsync(string experienceId, string section)
        {
            var response = await Handler.HandleAsync(
                Request(Protocol.ExperienceGet,
                    new ExperienceGetRequest(ScopeId, experienceId, section)),
                CancellationToken.None);
            AssertSuccess(response);
            return response.Result!.Value;
        }

        public async Task<JsonElement> GetFollowUpAsync(string followUpId)
        {
            var response = await Handler.HandleAsync(
                Request(Protocol.FollowUpList, new FollowUpListRequest(ScopeId, Limit: 200)),
                CancellationToken.None);
            AssertSuccess(response);
            foreach (var item in response.Result!.Value.GetProperty("items").EnumerateArray())
            {
                if (item.GetProperty("followUpId").GetString() == followUpId)
                {
                    return item;
                }
            }

            throw new Xunit.Sdk.XunitException($"Follow-up {followUpId} was not listed.");
        }

        public void AssertLogsDoNotContain(params string[] forbidden)
        {
            foreach (var entry in Logger.Entries)
            {
                foreach (var value in forbidden)
                {
                    Assert.DoesNotContain(value, entry, StringComparison.Ordinal);
                }
            }
        }

        public async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
        }

        public async Task<string?> ScalarAsync(
            string sql,
            params (string Name, object? Value)[] parameters)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return (await command.ExecuteScalarAsync())?.ToString();
        }

        public async Task<string?> MemorySourceStateAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT source_state FROM MemoryItems WHERE memory_id=$id;";
            command.Parameters.AddWithValue("$id", memoryId);
            return (await command.ExecuteScalarAsync())?.ToString();
        }

        public async Task<List<AuditRow>> AuditRowsAsync(string eventType)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT event_id, task_id, event_type, details_json, event_key
                FROM AuditEvents WHERE event_type=$type ORDER BY event_id;
                """;
            command.Parameters.AddWithValue("$type", eventType);
            var results = new List<AuditRow>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(new AuditRow(
                    reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    reader.GetString(3)));
            }

            return results;
        }

        public async Task<long> ForeignKeyViolationCountAsync()
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await command.ExecuteReaderAsync();
            long count = 0;
            while (await reader.ReadAsync())
            {
                count++;
            }

            return count;
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }

            return ValueTask.CompletedTask;
        }

        private SqliteConnection OpenConnection() => new(
            new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                ForeignKeys = true,
                Pooling = false
            }.ToString());
    }
}
