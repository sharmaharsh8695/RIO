using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Experience;
using Rio.Persistence;
using Xunit;

namespace Rio.Persistence.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class ExperienceStage4StoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BoundedSearchAndChildPagesBindTokensAndReturnExactOffsets()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-b", "scope-a");

        var experiences = new List<TaskExperience>();
        for (var index = 0; index < 4; index++)
        {
            experiences.Add(await fixture.Store.RecordAsync(new ExperienceDraft
            {
                TaskId = $"task-{index}",
                ScopeId = "scope-a",
                Objective = $"Objective {index}.",
                Outcome = index % 2 == 0 ? ExperienceOutcome.Succeeded : ExperienceOutcome.Failed,
                Importance = 50,
                AttemptId = $"attempt-{index}",
                EntityIds = index == 0 ? ["entity-a"] : null,
                Artifacts = index == 0
                    ? [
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
                    : null,
                Decisions = index == 0
                    ? [
                        new DecisionDraft { Summary = "Decision one.", Rationale = "Rationale one." },
                        new DecisionDraft { Summary = "Decision two." }
                    ]
                    : null,
                FollowUps = index == 0
                    ? [
                        new FollowUpDraft
                        {
                            SourceKind = FollowUpSourceKind.Experience,
                            ScopeId = "scope-a",
                            Text = "Follow up one.",
                            Priority = "normal"
                        },
                        new FollowUpDraft
                        {
                            SourceKind = FollowUpSourceKind.Experience,
                            ScopeId = "scope-a",
                            Text = "Follow up two.",
                            Priority = "normal"
                        }
                    ]
                    : null
            }, CancellationToken.None));
        }

        var other = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "other-task",
            ScopeId = "scope-b",
            Objective = "Other scope objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "other-attempt"
        }, CancellationToken.None);

        var expectedOrder = experiences
            .OrderByDescending(item => item.CreatedUtc)
            .ThenByDescending(item => item.ExperienceId, StringComparer.Ordinal)
            .Select(item => item.ExperienceId)
            .ToArray();

        // Existing SearchAsync remains unbounded by any response selection callback.
        var full = await fixture.Store.SearchAsync(
            new ExperienceQuery { ScopeId = "scope-a", Limit = 2 }, CancellationToken.None);
        Assert.Equal(2, full.Items.Count);
        Assert.Equal(expectedOrder[0], full.Items[0].ExperienceId);
        Assert.Equal(expectedOrder[1], full.Items[1].ExperienceId);
        Assert.NotNull(full.ContinuationToken);

        // A bounded selector controls the returned prefix; every continuation offset reflects it.
        var seen = new List<string>();
        string? token = null;
        string? firstToken = null;
        do
        {
            var page = await fixture.Store.SearchBoundedAsync(
                new ExperienceQuery { ScopeId = "scope-a", Limit = 2, ContinuationToken = token },
                (candidates, _) => Math.Min(1, candidates.Count),
                CancellationToken.None);
            Assert.Single(page.Items);
            seen.Add(page.Items[0].ExperienceId);
            token = page.ContinuationToken;
            firstToken ??= token;
        }
        while (token is not null);

        Assert.Equal(expectedOrder, seen);
        Assert.NotNull(firstToken);
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Outcome = ExperienceOutcome.Succeeded,
                    ContinuationToken = firstToken
                },
                static (candidates, _) => candidates.Count,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    EntityId = "entity-a",
                    ContinuationToken = firstToken
                },
                static (candidates, _) => candidates.Count,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery { ScopeId = "scope-b", ContinuationToken = firstToken },
                static (candidates, _) => candidates.Count,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    ContinuationToken = Tamper(firstToken!)
                },
                static (candidates, _) => candidates.Count,
                CancellationToken.None));

        var rich = await fixture.Store.GetAsync(experiences[0].ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(rich);
        Assert.Equal(2, rich!.Decisions.Count);
        Assert.Equal(2, rich.FollowUps.Count);
        Assert.Single(rich.Entities);
        Assert.Equal(2, rich.Artifacts.Count);

        var expectedDecisionIds = rich.Decisions
            .OrderBy(item => item.DecidedUtc)
            .ThenBy(item => item.DecisionId, StringComparer.Ordinal)
            .Select(item => item.DecisionId)
            .ToArray();
        var firstDecisionPage = await fixture.Store.GetDecisionPageAsync(
            rich.ExperienceId, "scope-a", 50, null,
            (candidates, _) => Math.Min(1, candidates.Count), CancellationToken.None);
        Assert.Single(firstDecisionPage.Items);
        Assert.Equal(expectedDecisionIds[0], firstDecisionPage.Items[0].DecisionId);
        Assert.NotNull(firstDecisionPage.ContinuationToken);
        var secondDecisionPage = await fixture.Store.GetDecisionPageAsync(
            rich.ExperienceId, "scope-a", 50, firstDecisionPage.ContinuationToken,
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Single(secondDecisionPage.Items);
        Assert.Equal(expectedDecisionIds[1], secondDecisionPage.Items[0].DecisionId);
        Assert.Null(secondDecisionPage.ContinuationToken);

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.GetEntityLinkPageAsync(
                rich.ExperienceId, "scope-a", 50, firstDecisionPage.ContinuationToken!,
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.GetDecisionPageAsync(
                experiences[1].ExperienceId, "scope-a", 50, firstDecisionPage.ContinuationToken!,
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.GetDecisionPageAsync(
                rich.ExperienceId, "scope-b", 50, firstDecisionPage.ContinuationToken!,
                static (candidates, _) => candidates.Count, CancellationToken.None));

        var followUps = await fixture.Store.GetFollowUpPageAsync(
            rich.ExperienceId, "scope-a", 50, null,
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Equal(2, followUps.Items.Count);
        Assert.Null(followUps.ContinuationToken);
        Assert.Equal(
            followUps.Items.OrderBy(item => item.CreatedUtc)
                .ThenBy(item => item.FollowUpId, StringComparer.Ordinal).Select(item => item.FollowUpId),
            followUps.Items.Select(item => item.FollowUpId));

        var entities = await fixture.Store.GetEntityLinkPageAsync(
            rich.ExperienceId, "scope-a", 50, null,
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Single(entities.Items);
        Assert.Equal("entity-a", entities.Items[0].EntityId);
        Assert.Null(entities.ContinuationToken);

        var artifacts = await fixture.Store.GetArtifactLinkPageAsync(
            rich.ExperienceId, "scope-a", 50, null,
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Equal(["artifact-a", "artifact-b"],
            artifacts.Items.Select(item => item.ArtifactId).ToArray());
        Assert.Null(artifacts.ContinuationToken);

        var empty = await fixture.Store.GetDecisionPageAsync(
            other.ExperienceId, "scope-b", 50, null,
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Empty(empty.Items);
        Assert.Null(empty.ContinuationToken);

        var followUpFirst = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", State = FollowUpState.Open, Limit = 50 },
            (candidates, _) => Math.Min(1, candidates.Count), CancellationToken.None);
        Assert.Single(followUpFirst.Items);
        Assert.NotNull(followUpFirst.ContinuationToken);
        var followUpSecond = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery
            {
                ScopeId = "scope-a",
                State = FollowUpState.Open,
                Limit = 50,
                ContinuationToken = followUpFirst.ContinuationToken
            },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Single(followUpSecond.Items);
        Assert.Null(followUpSecond.ContinuationToken);

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Suggested,
                    ContinuationToken = followUpFirst.ContinuationToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    ExperienceId = rich.ExperienceId,
                    State = FollowUpState.Open,
                    ContinuationToken = followUpFirst.ContinuationToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-b",
                    State = FollowUpState.Open,
                    ContinuationToken = followUpFirst.ContinuationToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Open,
                    ContinuationToken = Tamper(followUpFirst.ContinuationToken!)
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
    }

    [Fact]
    public async Task CorrectionTransactionPreservesImmutableStateAndAuditsWithoutContent()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");

        var started = Start.AddMinutes(-5);
        var completed = Start.AddMinutes(-1);
        var verified = Start.AddMinutes(-3);
        var recorded = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-correction",
            SessionId = "session-correction",
            ScopeId = "scope-a",
            Objective = "CORRECTION_OBJECTIVE_MARKER exact text.",
            Outcome = ExperienceOutcome.Partial,
            ExecutionSummary = "OLD_EXECUTION_MARKER",
            OutcomeSummary = "OLD_OUTCOME_MARKER",
            DecisionSummary = "OLD_DECISION_MARKER",
            Importance = 77,
            Sensitivity = ExperienceSensitivity.Personal,
            RetentionClass = ExperienceRetentionClass.Long,
            SourceTrust = ExperienceSourceTrust.TrustedUser,
            PolicyVersion = "m1b-v1",
            StartedUtc = started,
            CompletedUtc = completed,
            LastVerifiedUtc = verified,
            DerivedStale = true,
            AttemptId = "attempt-correction",
            Decisions = [new DecisionDraft { Summary = "DECISION_CHILD_MARKER" }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    SourceRef = "step-1",
                    ScopeId = "scope-a",
                    Text = "FOLLOWUP_CHILD_MARKER",
                    Priority = "PRIORITY_CHILD_MARKER",
                    DueUtc = Start.AddDays(1),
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
        var before = await fixture.Store.GetAsync(recorded.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(before);

        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        const string newExecution = "NEW_EXECUTION_MARKER";
        const string newDecision = "NEW_DECISION_MARKER";
        var expectedHash = ContentHash(
            before!.Objective, before.Outcome, newExecution, null, newDecision);
        var corrected = await fixture.Store.CorrectAsync(
            before.ExperienceId, "scope-a", "corr-op-1", before.ContentHash, "user_correction",
            newExecution, null, newDecision, CancellationToken.None);

        Assert.Equal(before.ExperienceId, corrected.ExperienceId);
        Assert.Equal(before.TaskId, corrected.TaskId);
        Assert.Equal("scope-a", corrected.ScopeId);
        Assert.Equal(expectedHash, corrected.ContentHash);
        Assert.Equal(
            ["decisionSummary", "executionSummary", "outcomeSummary"],
            corrected.ChangedFields.ToArray());

        var after = await fixture.Store.GetAsync(before.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(after);
        Assert.Equal(newExecution, after!.ExecutionSummary);
        Assert.Null(after.OutcomeSummary);
        Assert.Equal(newDecision, after.DecisionSummary);
        Assert.Equal(expectedHash, after.ContentHash);
        Assert.Equal(before.Objective, after.Objective);
        Assert.Equal(before.ObjectiveHash, after.ObjectiveHash);
        Assert.Equal(before.TaskId, after.TaskId);
        Assert.Equal(before.ExperienceId, after.ExperienceId);
        Assert.Equal(before.ScopeId, after.ScopeId);
        Assert.Equal(before.SessionId, after.SessionId);
        Assert.Equal(before.CreatedUtc, after.CreatedUtc);
        Assert.Equal(before.StartedUtc, after.StartedUtc);
        Assert.Equal(before.CompletedUtc, after.CompletedUtc);
        Assert.Equal(before.LastVerifiedUtc, after.LastVerifiedUtc);
        Assert.Equal(verified, after.LastVerifiedUtc);
        Assert.Equal(before.Outcome, after.Outcome);
        Assert.Equal(before.Importance, after.Importance);
        Assert.Equal(before.Sensitivity, after.Sensitivity);
        Assert.Equal(before.RetentionClass, after.RetentionClass);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.SourceTrust, after.SourceTrust);
        Assert.Equal(before.PolicyVersion, after.PolicyVersion);
        Assert.Equal(before.DerivedStale, after.DerivedStale);
        Assert.True(after.DerivedStale);
        Assert.Equal(before.Decisions.Select(item => (item.DecisionId, item.Summary, item.Rationale, item.DecidedUtc)),
            after.Decisions.Select(item => (item.DecisionId, item.Summary, item.Rationale, item.DecidedUtc)));
        Assert.Equal(before.FollowUps.Select(item => (item.FollowUpId, item.Text, item.Priority, item.State)),
            after.FollowUps.Select(item => (item.FollowUpId, item.Text, item.Priority, item.State)));
        Assert.Equal(before.Entities.Select(item => item.EntityId), after.Entities.Select(item => item.EntityId));
        Assert.Equal(before.Artifacts.Select(item => (item.ArtifactId, item.Role)),
            after.Artifacts.Select(item => (item.ArtifactId, item.Role)));

        var correctedAudits = await fixture.AuditRowsAsync("experience.corrected");
        var audit = Assert.Single(correctedAudits);
        Assert.Equal("experience.corrected:corr-op-1", audit.EventKey);
        using (var document = JsonDocument.Parse(audit.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal(before.ExperienceId, root.GetProperty("experienceId").GetString());
            Assert.Equal(before.TaskId, root.GetProperty("taskId").GetString());
            Assert.Equal("scope-a", root.GetProperty("scopeId").GetString());
            Assert.Equal(before.ContentHash, root.GetProperty("oldContentHash").GetString());
            Assert.Equal(expectedHash, root.GetProperty("newContentHash").GetString());
            Assert.Equal("user_correction", root.GetProperty("reasonCode").GetString());
            Assert.Equal("corr-op-1", root.GetProperty("operationId").GetString());
            Assert.Equal(
                ["decisionSummary", "executionSummary", "outcomeSummary"],
                root.GetProperty("changedFields").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray());
            Assert.Matches("^[0-9a-f]{64}$", root.GetProperty("requestFingerprint").GetString());
            Assert.Equal(ExperiencePolicy.Format(fixture.Clock.UtcNow),
                root.GetProperty("timestamp").GetString());
        }

        AssertForbiddenContent(audit.DetailsJson,
            "CORRECTION_OBJECTIVE_MARKER", "OLD_EXECUTION_MARKER", "OLD_OUTCOME_MARKER",
            "OLD_DECISION_MARKER", newExecution, newDecision, "DECISION_CHILD_MARKER",
            "FOLLOWUP_CHILD_MARKER", "PRIORITY_CHILD_MARKER");

        var replayed = await fixture.Store.CorrectAsync(
            before.ExperienceId, "scope-a", "corr-op-1", before.ContentHash, "user_correction",
            newExecution, null, newDecision, CancellationToken.None);
        Assert.Equal(corrected, replayed with { ChangedFields = corrected.ChangedFields });
        Assert.Single(await fixture.AuditRowsAsync("experience.corrected"));

        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-op-1", before.ContentHash, "user_correction",
                "DIFFERENT_EXECUTION_MARKER", null, newDecision, CancellationToken.None));
        var conflicts = await fixture.AuditRowsAsync("experience.correct_conflict");
        var conflict = Assert.Single(conflicts);
        Assert.StartsWith("experience.correct_conflict:corr-op-1:", conflict.EventKey);
        AssertForbiddenContent(conflict.DetailsJson,
            "CORRECTION_OBJECTIVE_MARKER", "OLD_EXECUTION_MARKER", newExecution,
            "DIFFERENT_EXECUTION_MARKER", newDecision, "DECISION_CHILD_MARKER",
            "FOLLOWUP_CHILD_MARKER", "PRIORITY_CHILD_MARKER");

        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-op-1", before.ContentHash, "user_correction",
                "DIFFERENT_EXECUTION_MARKER", null, newDecision, CancellationToken.None));
        Assert.Single(await fixture.AuditRowsAsync("experience.correct_conflict"));

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-noop", expectedHash, "user_correction",
                newExecution, null, newDecision, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-stale", ExperiencePolicy.Hash("stale"),
                "user_correction", "STALE_MARKER", null, newDecision, CancellationToken.None));
        Assert.Single(await fixture.AuditRowsAsync("experience.corrected"));

        await fixture.ExecuteAsync(
            "UPDATE TaskExperiences SET status='archived' WHERE experience_id=$id;",
            ("$id", before.ExperienceId));
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-archived", expectedHash, "user_correction",
                "ARCHIVED_MARKER", null, newDecision, CancellationToken.None));
        await fixture.ExecuteAsync(
            "UPDATE TaskExperiences SET status='active' WHERE experience_id=$id;",
            ("$id", before.ExperienceId));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        const string laterExecution = "LATER_EXECUTION_MARKER";
        var laterHash = ContentHash(
            before.Objective, before.Outcome, laterExecution, null, newDecision);
        var later = await fixture.Store.CorrectAsync(
            before.ExperienceId, "scope-a", "corr-op-2", expectedHash, "user_correction",
            laterExecution, null, newDecision, CancellationToken.None);
        Assert.Equal(laterHash, later.ContentHash);
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-a", "corr-op-1", before.ContentHash, "user_correction",
                newExecution, null, newDecision, CancellationToken.None));
        var unchanged = await fixture.Store.GetAsync(before.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.Equal(laterExecution, unchanged!.ExecutionSummary);
        Assert.Equal(laterHash, unchanged.ContentHash);

        var otherScope = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-other-scope",
            ScopeId = "scope-b",
            Objective = "Other scope objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "attempt-other-scope"
        }, CancellationToken.None);
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.CorrectAsync(
                before.ExperienceId, "scope-b", "corr-cross-scope", laterHash,
                "user_correction", "CROSS_SCOPE_MARKER", null, null, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.CorrectAsync(
                otherScope.ExperienceId, "scope-a", "corr-other-target", laterHash,
                "user_correction", "OTHER_TARGET_MARKER", null, null, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.CorrectAsync(
                "missing-experience", "scope-a", "corr-unknown", laterHash,
                "user_correction", "UNKNOWN_TARGET_MARKER", null, null, CancellationToken.None));

        var deleted = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-delete-correction",
            ScopeId = "scope-a",
            Objective = "Deleted correction target.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "attempt-delete-correction"
        }, CancellationToken.None);
        await fixture.Store.DeleteAsync(
            deleted.ExperienceId, "scope-a", "delete-correction-target", "cleanup",
            CancellationToken.None);
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.CorrectAsync(
                deleted.ExperienceId, "scope-a", "corr-deleted", deleted.ContentHash,
                "user_correction", "DELETED_TARGET_MARKER", null, null, CancellationToken.None));

        var rollbackTarget = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-rollback-correction",
            ScopeId = "scope-a",
            Objective = "Rollback correction objective.",
            ExecutionSummary = "ROLLBACK_OLD_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "attempt-rollback-correction"
        }, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.ExecuteAsync("""
            CREATE TRIGGER fail_correction_audit
            BEFORE INSERT ON AuditEvents
            WHEN NEW.event_type = 'experience.corrected'
            BEGIN
                SELECT RAISE(ABORT, 'forced correction audit failure');
            END;
            """);
        try
        {
            await Assert.ThrowsAsync<SqliteException>(() =>
                fixture.Store.CorrectAsync(
                    rollbackTarget.ExperienceId, "scope-a", "corr-rollback",
                    rollbackTarget.ContentHash, "user_correction", "ROLLBACK_NEW_MARKER",
                    null, null, CancellationToken.None));
        }
        finally
        {
            await fixture.ExecuteAsync("DROP TRIGGER fail_correction_audit;");
        }

        var rollbackAfter = await fixture.Store.GetAsync(
            rollbackTarget.ExperienceId, "scope-a", CancellationToken.None);
        Assert.Equal("ROLLBACK_OLD_MARKER", rollbackAfter!.ExecutionSummary);
        Assert.Equal(rollbackTarget.ContentHash, rollbackAfter.ContentHash);
        Assert.DoesNotContain(
            await fixture.AuditRowsAsync("experience.corrected"),
            row => row.EventKey == "experience.corrected:corr-rollback");
    }

    [Fact]
    public async Task FollowUpTransactionEnforcesVersionMatrixAndContentFreeAudit()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        var experience = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-followup",
            ScopeId = "scope-a",
            Objective = "Follow-up transaction objective.",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "attempt-followup"
        }, CancellationToken.None);

        var due = Start.AddDays(1).ToOffset(TimeSpan.FromHours(2));
        var created = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, "scope-a", new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                SourceRef = "step-1",
                ScopeId = "scope-a",
                Text = "FOLLOWUP_ORIGINAL_TEXT",
                DueUtc = due,
                Priority = "PRIORITY_ORIGINAL_MARKER",
                State = FollowUpState.Suggested,
                DecidedBy = "previous-actor"
            }, CancellationToken.None);
        var originalVersion = ExperiencePolicy.ComputeFollowUpVersion(created);
        Assert.Matches("^[0-9a-f]{64}$", originalVersion);

        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-stale", ExperiencePolicy.Hash("stale"),
                "edit", "STALE_TEXT_MARKER", null, "high", FollowUpState.Suggested,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-noop", originalVersion, "edit",
                created.Text, due, created.Priority, FollowUpState.Suggested, CancellationToken.None));
        Assert.Empty(await fixture.AuditRowsAsync("followup.updated"));

        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        const string updatedText = "FOLLOWUP_UPDATED_TEXT_MARKER";
        const string updatedPriority = "PRIORITY_UPDATED_MARKER";
        var updated = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", created.FollowUpId, "fu-op-1", originalVersion, "edit",
            updatedText, null, updatedPriority, FollowUpState.Suggested, CancellationToken.None);
        Assert.Equal(created.FollowUpId, updated.FollowUpId);
        Assert.Equal(created.ExperienceId, updated.ExperienceId);
        Assert.Equal(created.ScopeId, updated.ScopeId);
        Assert.Equal(created.SourceKind, updated.SourceKind);
        Assert.Equal(created.SourceRef, updated.SourceRef);
        Assert.Equal(created.CreatedUtc, updated.CreatedUtc);
        Assert.Equal(updatedText, updated.Text);
        Assert.Null(updated.DueUtc);
        Assert.Equal(updatedPriority, updated.Priority);
        Assert.Equal(FollowUpState.Suggested, updated.State);
        Assert.Equal("previous-actor", updated.DecidedBy);
        Assert.Equal(fixture.Clock.UtcNow, updated.UpdatedUtc);
        var updatedVersion = ExperiencePolicy.ComputeFollowUpVersion(updated);
        Assert.NotEqual(originalVersion, updatedVersion);
        Assert.Matches("^[0-9a-f]{64}$", updatedVersion);

        var updatedAudit = Assert.Single(await fixture.AuditRowsAsync("followup.updated"));
        Assert.Equal("followup.updated:fu-op-1", updatedAudit.EventKey);
        using (var document = JsonDocument.Parse(updatedAudit.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal(created.FollowUpId, root.GetProperty("followUpId").GetString());
            Assert.Equal(experience.ExperienceId, root.GetProperty("experienceId").GetString());
            Assert.Equal("scope-a", root.GetProperty("scopeId").GetString());
            Assert.Equal("fu-op-1", root.GetProperty("operationId").GetString());
            Assert.Equal("edit", root.GetProperty("reasonCode").GetString());
            Assert.Equal("suggested", root.GetProperty("oldState").GetString());
            Assert.Equal("suggested", root.GetProperty("newState").GetString());
            Assert.Equal(originalVersion, root.GetProperty("oldVersion").GetString());
            Assert.Equal(updatedVersion, root.GetProperty("newVersion").GetString());
            Assert.Equal(["dueUtc", "priority", "text"],
                root.GetProperty("changedFields").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray());
            Assert.Matches("^[0-9a-f]{64}$", root.GetProperty("requestFingerprint").GetString());
        }

        AssertForbiddenContent(updatedAudit.DetailsJson,
            "FOLLOWUP_ORIGINAL_TEXT", updatedText, "PRIORITY_ORIGINAL_MARKER", updatedPriority,
            "2026-12-02T09:00:00.0000000+00:00", "2026-12-02T11:00:00.0000000+02:00",
            "step-1", "previous-actor");

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var replayed = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", created.FollowUpId, "fu-op-1", originalVersion, "edit",
            updatedText, null, updatedPriority, FollowUpState.Suggested, CancellationToken.None);
        Assert.Equal(updated.FollowUpId, replayed.FollowUpId);
        Assert.Equal(updated.Text, replayed.Text);
        Assert.Equal(updated.UpdatedUtc, replayed.UpdatedUtc);
        Assert.Equal(updatedVersion, ExperiencePolicy.ComputeFollowUpVersion(replayed));
        Assert.Single(await fixture.AuditRowsAsync("followup.updated"));

        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-op-1", originalVersion, "edit",
                "FOLLOWUP_DIFFERENT_TEXT_MARKER", null, updatedPriority,
                FollowUpState.Suggested, CancellationToken.None));
        var conflictAudit = Assert.Single(await fixture.AuditRowsAsync("followup.update_conflict"));
        Assert.StartsWith("followup.update_conflict:fu-op-1:", conflictAudit.EventKey);
        AssertForbiddenContent(conflictAudit.DetailsJson,
            "FOLLOWUP_ORIGINAL_TEXT", updatedText, "FOLLOWUP_DIFFERENT_TEXT_MARKER",
            "PRIORITY_UPDATED_MARKER", "2026-12-02T07:00:00.0000000+00:00");
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-op-1", originalVersion, "edit",
                "FOLLOWUP_DIFFERENT_TEXT_MARKER", null, updatedPriority,
                FollowUpState.Suggested, CancellationToken.None));
        Assert.Single(await fixture.AuditRowsAsync("followup.update_conflict"));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var accepted = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", created.FollowUpId, "fu-op-2", updatedVersion, "accept",
            updatedText, null, updatedPriority, FollowUpState.Accepted, CancellationToken.None);
        Assert.Equal(FollowUpState.Accepted, accepted.State);
        Assert.Equal("owner", accepted.DecidedBy);
        var acceptedVersion = ExperiencePolicy.ComputeFollowUpVersion(accepted);
        Assert.NotEqual(updatedVersion, acceptedVersion);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var editedAccepted = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", created.FollowUpId, "fu-op-3", acceptedVersion, "edit",
            "ACCEPTED_EDITED_TEXT", null, updatedPriority, FollowUpState.Accepted,
            CancellationToken.None);
        Assert.Equal(FollowUpState.Accepted, editedAccepted.State);
        Assert.Equal("owner", editedAccepted.DecidedBy);
        var editedAcceptedVersion = ExperiencePolicy.ComputeFollowUpVersion(editedAccepted);

        // Later state advanced after fu-op-2; replaying the earlier operation returns conflict.
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-op-2", updatedVersion, "accept",
                updatedText, null, updatedPriority, FollowUpState.Accepted, CancellationToken.None));

        var completed = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", created.FollowUpId, "fu-op-4", editedAcceptedVersion, "complete",
            editedAccepted.Text, null, editedAccepted.Priority, FollowUpState.Completed,
            CancellationToken.None);
        Assert.Equal(FollowUpState.Completed, completed.State);
        Assert.Equal("owner", completed.DecidedBy);
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-op-5",
                ExperiencePolicy.ComputeFollowUpVersion(completed), "reopen",
                "TERMINAL_TEXT_MARKER", null, updatedPriority, FollowUpState.Accepted,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", created.FollowUpId, "fu-op-6",
                ExperiencePolicy.ComputeFollowUpVersion(completed), "edit",
                "TERMINAL_EDIT_MARKER", null, updatedPriority, FollowUpState.Completed,
                CancellationToken.None));

        var open = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, "scope-a", new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-a",
                Text = "Open follow-up.",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        await Assert.ThrowsAsync<ExperienceConflictException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", open.FollowUpId, "fu-op-expire",
                ExperiencePolicy.ComputeFollowUpVersion(open), "expire", open.Text, null,
                open.Priority, FollowUpState.Expired, CancellationToken.None));

        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-b", created.FollowUpId, "fu-op-scope",
                ExperiencePolicy.ComputeFollowUpVersion(completed), "edit",
                "CROSS_SCOPE_MARKER", null, "normal", FollowUpState.Accepted,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", "missing-followup", "fu-op-missing",
                ExperiencePolicy.ComputeFollowUpVersion(completed), "edit",
                "MISSING_MARKER", null, "normal", FollowUpState.Accepted,
                CancellationToken.None));

        await fixture.InsertProactiveFollowUpAsync("proactive-1", "scope-a",
            "PROACTIVE_TEXT_MARKER");
        var listed = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", Limit = 200 },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        var proactive = Assert.Single(listed.Items, item => item.FollowUpId == "proactive-1");
        Assert.Null(proactive.ExperienceId);
        var proactiveUpdated = await fixture.Store.UpdateFollowUpAsync(
            "scope-a", proactive.FollowUpId, "fu-op-proactive",
            ExperiencePolicy.ComputeFollowUpVersion(proactive), "accept",
            proactive.Text, null, proactive.Priority, FollowUpState.Accepted,
            CancellationToken.None);
        Assert.Equal(FollowUpState.Accepted, proactiveUpdated.State);
        Assert.Equal("owner", proactiveUpdated.DecidedBy);
        Assert.Null(proactiveUpdated.ExperienceId);

        await fixture.Store.DeleteAsync(
            experience.ExperienceId, "scope-a", "delete-followup-experience", "cleanup",
            CancellationToken.None);
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.UpdateFollowUpAsync(
                "scope-a", open.FollowUpId, "fu-op-deleted",
                ExperiencePolicy.ComputeFollowUpVersion(open), "edit",
                "DELETED_FOLLOWUP_MARKER", null, open.Priority, FollowUpState.Open,
                CancellationToken.None));
        var afterDelete = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", Limit = 200 },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Equal(["proactive-1"], afterDelete.Items.Select(item => item.FollowUpId).ToArray());

        var rollbackExperience = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-followup-rollback",
            ScopeId = "scope-a",
            Objective = "Follow-up rollback objective.",
            Outcome = ExperienceOutcome.Partial,
            Importance = 50,
            AttemptId = "attempt-followup-rollback"
        }, CancellationToken.None);
        var rollbackFollowUp = await fixture.Store.AddFollowUpAsync(
            rollbackExperience.ExperienceId, "scope-a", new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = "scope-a",
                Text = "ROLLBACK_FOLLOWUP_OLD_MARKER",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.ExecuteAsync("""
            CREATE TRIGGER fail_followup_audit
            BEFORE INSERT ON AuditEvents
            WHEN NEW.event_type = 'followup.updated'
            BEGIN
                SELECT RAISE(ABORT, 'forced followup audit failure');
            END;
            """);
        try
        {
            await Assert.ThrowsAsync<SqliteException>(() =>
                fixture.Store.UpdateFollowUpAsync(
                    "scope-a", rollbackFollowUp.FollowUpId, "fu-op-rollback",
                    ExperiencePolicy.ComputeFollowUpVersion(rollbackFollowUp), "edit",
                    "ROLLBACK_FOLLOWUP_NEW_MARKER", null, "high", FollowUpState.Open,
                    CancellationToken.None));
        }
        finally
        {
            await fixture.ExecuteAsync("DROP TRIGGER fail_followup_audit;");
        }

        var rollbackAfter = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery
            {
                ScopeId = "scope-a",
                ExperienceId = rollbackExperience.ExperienceId
            },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        var rolledBack = Assert.Single(rollbackAfter.Items);
        Assert.Equal("ROLLBACK_FOLLOWUP_OLD_MARKER", rolledBack.Text);
        Assert.Equal(FollowUpState.Open, rolledBack.State);
        Assert.Equal(ExperiencePolicy.ComputeFollowUpVersion(rollbackFollowUp),
            ExperiencePolicy.ComputeFollowUpVersion(rolledBack));
        Assert.DoesNotContain(
            await fixture.AuditRowsAsync("followup.updated"),
            row => row.EventKey == "followup.updated:fu-op-rollback");

        foreach (var row in await fixture.AuditRowsAsync("followup.updated"))
        {
            AssertForbiddenContent(row.DetailsJson,
                "FOLLOWUP_ORIGINAL_TEXT", "FOLLOWUP_UPDATED_TEXT_MARKER",
                "FOLLOWUP_DIFFERENT_TEXT_MARKER", "ACCEPTED_EDITED_TEXT",
                "PROACTIVE_TEXT_MARKER", "ROLLBACK_FOLLOWUP_OLD_MARKER",
                "PRIORITY_ORIGINAL_MARKER", "PRIORITY_UPDATED_MARKER", "high",
                "2026-12-02T07:00:00.0000000+00:00");
        }

        foreach (var row in await fixture.AuditRowsAsync("followup.update_conflict"))
        {
            AssertForbiddenContent(row.DetailsJson,
                "FOLLOWUP_ORIGINAL_TEXT", "FOLLOWUP_UPDATED_TEXT_MARKER",
                "FOLLOWUP_DIFFERENT_TEXT_MARKER", "PRIORITY_UPDATED_MARKER");
        }
    }

    [Fact]
    public async Task ConcurrentCorrectionsAndFollowUpUpdatesHaveExactlyOneWinner()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var experience = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "task-concurrent",
            ScopeId = "scope-a",
            Objective = "Concurrent objective.",
            ExecutionSummary = "CONCURRENT_OLD_MARKER",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "attempt-concurrent"
        }, CancellationToken.None);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var first = RunCorrectionAsync(
            fixture, experience.ExperienceId, "concurrent-corr-1", experience.ContentHash,
            "CONCURRENT_WINNER_ONE");
        var second = RunCorrectionAsync(
            fixture, experience.ExperienceId, "concurrent-corr-2", experience.ContentHash,
            "CONCURRENT_WINNER_TWO");
        var results = await Task.WhenAll(first, second);
        Assert.Equal(1, results.Count(result => result == "ok"));
        Assert.Equal(1, results.Count(result => result == "conflict"));

        var after = await fixture.Store.GetAsync(experience.ExperienceId, "scope-a",
            CancellationToken.None);
        var winner = results[0] == "ok" ? "CONCURRENT_WINNER_ONE" : "CONCURRENT_WINNER_TWO";
        Assert.Equal(winner, after!.ExecutionSummary);
        Assert.Equal(
            ContentHash(after.Objective, after.Outcome, winner, null, null),
            after.ContentHash);
        Assert.Single(await fixture.AuditRowsAsync("experience.corrected"));
        Assert.Empty(await fixture.AuditRowsAsync("experience.correct_conflict"));

        var followUp = await fixture.Store.AddFollowUpAsync(
            experience.ExperienceId, "scope-a", new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = "scope-a",
                Text = "CONCURRENT_FOLLOWUP_OLD",
                Priority = "normal",
                State = FollowUpState.Open
            }, CancellationToken.None);
        var version = ExperiencePolicy.ComputeFollowUpVersion(followUp);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var followUpResults = await Task.WhenAll(
            RunFollowUpUpdateAsync(fixture, followUp.FollowUpId, "concurrent-fu-1", version,
                "CONCURRENT_FOLLOWUP_ONE"),
            RunFollowUpUpdateAsync(fixture, followUp.FollowUpId, "concurrent-fu-2", version,
                "CONCURRENT_FOLLOWUP_TWO"));
        Assert.Equal(1, followUpResults.Count(result => result == "ok"));
        Assert.Equal(1, followUpResults.Count(result => result == "conflict"));

        var listed = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", ExperienceId = experience.ExperienceId },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        var storedFollowUp = Assert.Single(listed.Items);
        var followUpWinner = followUpResults[0] == "ok"
            ? "CONCURRENT_FOLLOWUP_ONE"
            : "CONCURRENT_FOLLOWUP_TWO";
        Assert.Equal(followUpWinner, storedFollowUp.Text);
        Assert.Equal(FollowUpState.Open, storedFollowUp.State);
        Assert.Single(await fixture.AuditRowsAsync("followup.updated"));
        Assert.Empty(await fixture.AuditRowsAsync("followup.update_conflict"));
    }

    [Fact]
    public async Task DeleteRacingFollowUpUpdateSerializesWithoutDanglingRows()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");

        for (var iteration = 0; iteration < 6; iteration++)
        {
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            var experience = await fixture.Store.RecordAsync(new ExperienceDraft
            {
                TaskId = $"race-task-{iteration}",
                ScopeId = "scope-a",
                Objective = $"Race objective {iteration}.",
                Outcome = ExperienceOutcome.Succeeded,
                Importance = 50,
                AttemptId = $"race-attempt-{iteration}",
                Decisions = [new DecisionDraft { Summary = $"Race decision {iteration}." }],
                EntityIds = null
            }, CancellationToken.None);
            var followUp = await fixture.Store.AddFollowUpAsync(
                experience.ExperienceId, "scope-a", new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = $"RACE_OLD_TEXT_{iteration}",
                    Priority = "normal",
                    State = FollowUpState.Open
                }, CancellationToken.None);
            var version = ExperiencePolicy.ComputeFollowUpVersion(followUp);
            var updateOperationId = $"race-fu-op-{iteration}";
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));

            var updateTask = CaptureFollowUpUpdateAsync(
                fixture, followUp.FollowUpId, updateOperationId, version,
                $"RACE_NEW_TEXT_{iteration}");
            var deleteTask = CaptureDeleteAsync(
                fixture, experience.ExperienceId, $"race-delete-op-{iteration}");
            var outcomes = await Task.WhenAll(updateTask, deleteTask);
            var updateOutcome = outcomes[0];
            var deleteOutcome = outcomes[1];

            Assert.Equal("ok", deleteOutcome);
            Assert.Contains(updateOutcome, new[] { "ok", "not_found" });
            Assert.Equal("0", await fixture.ScalarAsync(
                "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
            Assert.Equal("0", await fixture.ScalarAsync(
                "SELECT COUNT(*) FROM ExperienceDecisions WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
            Assert.Equal("0", await fixture.ScalarAsync(
                "SELECT COUNT(*) FROM ExperienceEntities WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
            Assert.Equal("0", await fixture.ScalarAsync(
                "SELECT COUNT(*) FROM ExperienceArtifacts WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
            Assert.Equal(0, await fixture.ForeignKeyViolationCountAsync());

            var updatedRows = (await fixture.AuditRowsAsync("followup.updated"))
                .Where(row => row.EventKey == $"followup.updated:{updateOperationId}")
                .ToList();
            if (updateOutcome == "not_found")
            {
                Assert.Empty(updatedRows);
            }
            else
            {
                var updatedAudit = Assert.Single(updatedRows);
                Assert.DoesNotContain($"RACE_OLD_TEXT_{iteration}", updatedAudit.DetailsJson);
                Assert.DoesNotContain($"RACE_NEW_TEXT_{iteration}", updatedAudit.DetailsJson);
            }

            var deletedAudit = (await fixture.AuditRowsAsync("experience.deleted"))
                .Where(row => row.EventKey == $"experience.delete:race-delete-op-{iteration}")
                .ToList();
            var deleted = Assert.Single(deletedAudit);
            Assert.DoesNotContain($"RACE_OLD_TEXT_{iteration}", deleted.DetailsJson);
            Assert.DoesNotContain($"RACE_NEW_TEXT_{iteration}", deleted.DetailsJson);
            Assert.DoesNotContain($"Race objective {iteration}.", deleted.DetailsJson);
        }
    }

    [Fact]
    public async Task ExperienceListAndFollowUpListTokensAreAuthenticatedAndBound()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-b", "scope-a");

        var rich = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "auth-rich-task",
            ScopeId = "scope-a",
            Objective = "Rich objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "auth-rich-attempt",
            Decisions =
            [
                new DecisionDraft { Summary = "Decision one." },
                new DecisionDraft { Summary = "Decision two." }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Follow up one.",
                    Priority = "normal"
                },
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Follow up two.",
                    Priority = "normal"
                }
            ],
            EntityIds = ["entity-a"],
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
        }, CancellationToken.None);
        for (var index = 0; index < 3; index++)
        {
            await fixture.Store.RecordAsync(new ExperienceDraft
            {
                TaskId = $"auth-task-{index}",
                ScopeId = "scope-a",
                Objective = $"Objective {index}.",
                Outcome = index % 2 == 0 ? ExperienceOutcome.Succeeded : ExperienceOutcome.Failed,
                Importance = 50,
                AttemptId = $"auth-attempt-{index}"
            }, CancellationToken.None);
        }

        PageItemSelector<ExperienceHit> takeOneHit = (candidates, _) =>
            Math.Min(1, candidates.Count);
        var listPage = await fixture.Store.SearchBoundedAsync(
            new ExperienceQuery { ScopeId = "scope-a", Limit = 2 },
            takeOneHit, CancellationToken.None);
        var listToken = Assert.IsType<string>(listPage.ContinuationToken);
        Assert.Matches("^[A-Za-z0-9_-]{1,512}$", listToken);
        var listNext = await fixture.Store.SearchBoundedAsync(
            new ExperienceQuery
            {
                ScopeId = "scope-a",
                Limit = 2,
                ContinuationToken = listToken
            },
            takeOneHit, CancellationToken.None);
        Assert.Single(listNext.Items);
        Assert.NotEqual(listPage.Items[0].ExperienceId, listNext.Items[0].ExperienceId);

        foreach (var mutated in new[]
                 {
                     WithModifiedOffset(listToken, "2"),
                     WithModifiedTag(listToken, "rio.experience.decisions.v1"),
                     WithModifiedBinding(listToken, new string('0', 64)),
                     WithModifiedMac(listToken),
                     listToken[..^1],
                     listToken[..^8],
                     listToken[..16],
                     "not-base64!",
                     "A",
                     listToken + "="
                 })
        {
            await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                fixture.Store.SearchBoundedAsync(
                    new ExperienceQuery
                    {
                        ScopeId = "scope-a",
                        Limit = 2,
                        ContinuationToken = mutated
                    },
                    takeOneHit, CancellationToken.None));
        }

        var filteredPage = await fixture.Store.SearchBoundedAsync(
            new ExperienceQuery
            {
                ScopeId = "scope-a",
                Outcome = ExperienceOutcome.Succeeded,
                Limit = 2
            },
            takeOneHit, CancellationToken.None);
        var filteredToken = Assert.IsType<string>(filteredPage.ContinuationToken);
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Limit = 2,
                    ContinuationToken = filteredToken
                },
                takeOneHit, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-b",
                    Limit = 2,
                    ContinuationToken = listToken
                },
                takeOneHit, CancellationToken.None));

        PageItemSelector<FollowUp> takeOneFollowUp = (candidates, _) =>
            Math.Min(1, candidates.Count);
        var followUpPage = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", State = FollowUpState.Open, Limit = 50 },
            takeOneFollowUp, CancellationToken.None);
        var followUpToken = Assert.IsType<string>(followUpPage.ContinuationToken);
        Assert.Matches("^[A-Za-z0-9_-]{1,512}$", followUpToken);
        var followUpNext = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery
            {
                ScopeId = "scope-a",
                State = FollowUpState.Open,
                Limit = 50,
                ContinuationToken = followUpToken
            },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Single(followUpNext.Items);
        Assert.Null(followUpNext.ContinuationToken);

        foreach (var mutated in new[]
                 {
                     WithModifiedOffset(followUpToken, "2"),
                     WithModifiedTag(followUpToken, "rio.experience.entities.v1"),
                     WithModifiedBinding(followUpToken, new string('0', 64)),
                     WithModifiedMac(followUpToken),
                     followUpToken[..^1],
                     followUpToken[..^8],
                     followUpToken[..16],
                     "not-base64!",
                     "A",
                     followUpToken + "="
                 })
        {
            await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                fixture.Store.ListFollowUpsAsync(
                    new FollowUpQuery
                    {
                        ScopeId = "scope-a",
                        State = FollowUpState.Open,
                        Limit = 50,
                        ContinuationToken = mutated
                    },
                    takeOneFollowUp, CancellationToken.None));
        }

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Suggested,
                    Limit = 50,
                    ContinuationToken = followUpToken
                },
                takeOneFollowUp, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    ExperienceId = rich.ExperienceId,
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = followUpToken
                },
                takeOneFollowUp, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-b",
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = followUpToken
                },
                takeOneFollowUp, CancellationToken.None));

        // Tokens are not interchangeable across list families.
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = listToken
                },
                takeOneFollowUp, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Limit = 2,
                    ContinuationToken = followUpToken
                },
                takeOneHit, CancellationToken.None));
    }

    [Fact]
    public async Task ExperienceGetChildTokensAreAuthenticatedBoundAndSectionScoped()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertEntityAsync("entity-b", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-b", "scope-a");

        var experience = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "child-auth-task",
            ScopeId = "scope-a",
            Objective = "Child objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "child-auth-attempt",
            Decisions =
            [
                new DecisionDraft { Summary = "Child decision one." },
                new DecisionDraft { Summary = "Child decision two." }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Child follow up one.",
                    Priority = "normal"
                },
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Child follow up two.",
                    Priority = "normal"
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
        }, CancellationToken.None);
        var otherExperience = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "child-auth-other-task",
            ScopeId = "scope-a",
            Objective = "Other child objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "child-auth-other-attempt"
        }, CancellationToken.None);
        await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "child-auth-cross-scope-task",
            ScopeId = "scope-b",
            Objective = "Cross-scope objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "child-auth-cross-scope-attempt"
        }, CancellationToken.None);

        var sections = new[] { "decisions", "followups", "entities", "artifacts" };
        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            var first = await GetSectionAsync(fixture.Store, experience.ExperienceId, "scope-a",
                section, limit: 50, continuationToken: null,
                takeOne: true);
            Assert.Equal(1, first.ItemCount);
            var token = Assert.IsType<string>(first.Token);
            Assert.Matches("^[A-Za-z0-9_-]{1,512}$", token);
            tokens[section] = token;
            var next = await GetSectionAsync(fixture.Store, experience.ExperienceId, "scope-a",
                section, limit: 50, continuationToken: token, takeOne: false);
            Assert.Equal(1, next.ItemCount);
            Assert.Null(next.Token);
        }

        foreach (var section in sections)
        {
            var token = tokens[section];
            foreach (var mutated in new[]
                     {
                         WithModifiedOffset(token, "2"),
                         WithModifiedTag(token, "rio.experience.search.v1"),
                         WithModifiedBinding(token, new string('a', 64)),
                         WithModifiedMac(token),
                         token[..^1],
                         token[..^8],
                         token[..16],
                         "not-base64!",
                         "A",
                         token + "="
                     })
            {
                await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                    GetSectionAsync(fixture.Store, experience.ExperienceId, "scope-a", section,
                        limit: 50, continuationToken: mutated, takeOne: false));
            }

            foreach (var otherSection in sections.Where(item => item != section))
            {
                await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                    GetSectionAsync(fixture.Store, experience.ExperienceId, "scope-a",
                        otherSection, limit: 50, continuationToken: token, takeOne: false));
            }

            await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                GetSectionAsync(fixture.Store, otherExperience.ExperienceId, "scope-a", section,
                    limit: 50, continuationToken: token, takeOne: false));
            await Assert.ThrowsAsync<ExperienceValidationException>(() =>
                GetSectionAsync(fixture.Store, experience.ExperienceId, "scope-b", section,
                    limit: 50, continuationToken: token, takeOne: false));
        }

        var followUpList = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery
            {
                ScopeId = "scope-a",
                ExperienceId = experience.ExperienceId,
                State = FollowUpState.Open,
                Limit = 50
            },
            (candidates, _) => Math.Min(1, candidates.Count), CancellationToken.None);
        var followUpListToken = Assert.IsType<string>(followUpList.ContinuationToken);
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.GetFollowUpPageAsync(
                experience.ExperienceId, "scope-a", 50, followUpListToken,
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    ExperienceId = experience.ExperienceId,
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = tokens["followups"]
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
    }

    [Fact]
    public async Task AuthenticatedTokensWorkOnSameStoreAndFailAfterRuntimeRestart()
    {
        await using var fixture = await StoreFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var rich = await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "restart-rich-task",
            ScopeId = "scope-a",
            Objective = "Restart objective.",
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 50,
            AttemptId = "restart-rich-attempt",
            Decisions =
            [
                new DecisionDraft { Summary = "Restart decision one." },
                new DecisionDraft { Summary = "Restart decision two." }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Restart follow up one.",
                    Priority = "normal"
                },
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Restart follow up two.",
                    Priority = "normal"
                }
            ]
        }, CancellationToken.None);
        await fixture.Store.RecordAsync(new ExperienceDraft
        {
            TaskId = "restart-second-task",
            ScopeId = "scope-a",
            Objective = "Second restart objective.",
            Outcome = ExperienceOutcome.Failed,
            Importance = 50,
            AttemptId = "restart-second-attempt"
        }, CancellationToken.None);

        PageItemSelector<ExperienceHit> takeOneHit = (candidates, _) =>
            Math.Min(1, candidates.Count);
        var listPage = await fixture.Store.SearchBoundedAsync(
            new ExperienceQuery { ScopeId = "scope-a", Limit = 1 },
            takeOneHit, CancellationToken.None);
        var listToken = Assert.IsType<string>(listPage.ContinuationToken);
        var decisionPage = await GetSectionAsync(fixture.Store, rich.ExperienceId, "scope-a",
            "decisions", limit: 50, continuationToken: null, takeOne: true);
        var decisionToken = Assert.IsType<string>(decisionPage.Token);
        var followUpListPage = await fixture.Store.ListFollowUpsAsync(
            new FollowUpQuery { ScopeId = "scope-a", State = FollowUpState.Open, Limit = 50 },
            (candidates, _) => Math.Min(1, candidates.Count), CancellationToken.None);
        var followUpListToken = Assert.IsType<string>(followUpListPage.ContinuationToken);

        // A token remains valid across repeated calls on the same store/runtime instance.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var listNext = await fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Limit = 1,
                    ContinuationToken = listToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None);
            Assert.Single(listNext.Items);
            var decisionNext = await GetSectionAsync(fixture.Store, rich.ExperienceId, "scope-a",
                "decisions", limit: 50, continuationToken: decisionToken, takeOne: false);
            Assert.Equal(1, decisionNext.ItemCount);
            var followUpNext = await fixture.Store.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = followUpListToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None);
            Assert.Single(followUpNext.Items);
        }

        // A new store/runtime instance over the same database has a fresh in-memory key.
        var restartedDatabase = new SqliteDatabase(fixture.DatabasePath);
        await restartedDatabase.InitializeAsync(CancellationToken.None);
        var restarted = new SqliteExperienceStore(
            restartedDatabase, fixture.Clock, fixture.Ids);
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            restarted.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Limit = 1,
                    ContinuationToken = listToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            restarted.GetDecisionPageAsync(
                rich.ExperienceId, "scope-a", 50, decisionToken,
                static (candidates, _) => candidates.Count, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            restarted.ListFollowUpsAsync(
                new FollowUpQuery
                {
                    ScopeId = "scope-a",
                    State = FollowUpState.Open,
                    Limit = 50,
                    ContinuationToken = followUpListToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));

        // Tokens issued after the restart are likewise rejected by the original instance.
        var restartedListPage = await restarted.SearchBoundedAsync(
            new ExperienceQuery { ScopeId = "scope-a", Limit = 1 },
            takeOneHit, CancellationToken.None);
        var restartedListToken = Assert.IsType<string>(restartedListPage.ContinuationToken);
        var restartedNext = await restarted.SearchBoundedAsync(
            new ExperienceQuery
            {
                ScopeId = "scope-a",
                Limit = 1,
                ContinuationToken = restartedListToken
            },
            static (candidates, _) => candidates.Count, CancellationToken.None);
        Assert.Single(restartedNext.Items);
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchBoundedAsync(
                new ExperienceQuery
                {
                    ScopeId = "scope-a",
                    Limit = 1,
                    ContinuationToken = restartedListToken
                },
                static (candidates, _) => candidates.Count, CancellationToken.None));
    }

    private static async Task<(int ItemCount, string? Token)> GetSectionAsync(
        SqliteExperienceStore store,
        string experienceId,
        string scopeId,
        string section,
        int limit,
        string? continuationToken,
        bool takeOne)
    {
        switch (section)
        {
            case "decisions":
            {
                PageItemSelector<ExperienceDecision> selector = takeOne
                    ? (candidates, _) => Math.Min(1, candidates.Count)
                    : static (candidates, _) => candidates.Count;
                var page = await store.GetDecisionPageAsync(experienceId, scopeId, limit,
                    continuationToken, selector, CancellationToken.None);
                return (page.Items.Count, page.ContinuationToken);
            }
            case "followups":
            {
                PageItemSelector<FollowUp> selector = takeOne
                    ? (candidates, _) => Math.Min(1, candidates.Count)
                    : static (candidates, _) => candidates.Count;
                var page = await store.GetFollowUpPageAsync(experienceId, scopeId, limit,
                    continuationToken, selector, CancellationToken.None);
                return (page.Items.Count, page.ContinuationToken);
            }
            case "entities":
            {
                PageItemSelector<ExperienceEntityLink> selector = takeOne
                    ? (candidates, _) => Math.Min(1, candidates.Count)
                    : static (candidates, _) => candidates.Count;
                var page = await store.GetEntityLinkPageAsync(experienceId, scopeId, limit,
                    continuationToken, selector, CancellationToken.None);
                return (page.Items.Count, page.ContinuationToken);
            }
            case "artifacts":
            {
                PageItemSelector<ExperienceArtifactLink> selector = takeOne
                    ? (candidates, _) => Math.Min(1, candidates.Count)
                    : static (candidates, _) => candidates.Count;
                var page = await store.GetArtifactLinkPageAsync(experienceId, scopeId, limit,
                    continuationToken, selector, CancellationToken.None);
                return (page.Items.Count, page.ContinuationToken);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
    }

    private static async Task<string> CaptureFollowUpUpdateAsync(
        StoreFixture fixture,
        string followUpId,
        string operationId,
        string expectedVersion,
        string text)
    {
        try
        {
            await fixture.Store.UpdateFollowUpAsync(
                "scope-a", followUpId, operationId, expectedVersion, "edit",
                text, null, "normal", FollowUpState.Open, CancellationToken.None);
            return "ok";
        }
        catch (ExperienceNotFoundException)
        {
            return "not_found";
        }
        catch (ExperienceConflictException)
        {
            return "conflict";
        }
    }

    private static async Task<string> CaptureDeleteAsync(
        StoreFixture fixture,
        string experienceId,
        string operationId)
    {
        await fixture.Store.DeleteAsync(
            experienceId, "scope-a", operationId, "user_request", CancellationToken.None);
        return "ok";
    }

    private static async Task<string> RunCorrectionAsync(
        StoreFixture fixture,
        string experienceId,
        string operationId,
        string expectedHash,
        string executionSummary)
    {
        try
        {
            await fixture.Store.CorrectAsync(
                experienceId, "scope-a", operationId, expectedHash, "user_correction",
                executionSummary, null, null, CancellationToken.None);
            return "ok";
        }
        catch (ExperienceConflictException)
        {
            return "conflict";
        }
    }

    private static async Task<string> RunFollowUpUpdateAsync(
        StoreFixture fixture,
        string followUpId,
        string operationId,
        string expectedVersion,
        string text)
    {
        try
        {
            await fixture.Store.UpdateFollowUpAsync(
                "scope-a", followUpId, operationId, expectedVersion, "edit",
                text, null, "normal", FollowUpState.Open, CancellationToken.None);
            return "ok";
        }
        catch (ExperienceConflictException)
        {
            return "conflict";
        }
    }

    private static string Tamper(string token) => WithModifiedOffset(token, "999");

    private static string WithModifiedOffset(string token, string offset) =>
        ModifyPayload(token, parts =>
        {
            parts[^1] = offset;
            return parts;
        });

    private static string WithModifiedTag(string token, string tag) =>
        ModifyPayload(token, parts =>
        {
            parts[1] = tag;
            return parts;
        });

    private static string WithModifiedBinding(string token, string binding) =>
        ModifyPayload(token, parts =>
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

    private static string ModifyPayload(string token, Func<string[], string[]> modify)
    {
        const int macLength = 32;
        var bytes = DecodeBase64Url(token);
        Assert.True(bytes.Length > macLength);
        var payload = Encoding.UTF8.GetString(bytes, 0, bytes.Length - macLength);
        var parts = payload.Split('\n');
        Assert.Equal(4, parts.Length);
        var modifiedPayload = Encoding.UTF8.GetBytes(string.Join('\n', modify(parts)));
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

    private static string ContentHash(
        string objective,
        ExperienceOutcome outcome,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary)
    {
        var builder = new StringBuilder("experience-content-v1;");
        AppendPart(builder, objective);
        AppendPart(builder, ExperiencePolicy.ToWire(outcome));
        AppendPart(builder, executionSummary);
        AppendPart(builder, outcomeSummary);
        AppendPart(builder, decisionSummary);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static void AppendPart(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-:");
            return;
        }

        builder.Append(value.Length.ToString(CultureInfo.InvariantCulture))
            .Append(':')
            .Append(value);
    }

    private static void AssertForbiddenContent(string detailsJson, params string[] forbidden)
    {
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(value, detailsJson, StringComparison.Ordinal);
        }
    }

    private sealed record AuditRow(
        long EventId,
        string? TaskId,
        string EventType,
        string DetailsJson,
        string? EventKey);

    private sealed class MutableClock(DateTimeOffset start) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = start;

        public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
    }

    private sealed class StoreFixture : IAsyncDisposable
    {
        private StoreFixture(
            string directory,
            string databasePath,
            MutableClock clock,
            IncrementingIdGenerator ids,
            SqliteExperienceStore store)
        {
            Directory = directory;
            DatabasePath = databasePath;
            Clock = clock;
            Ids = ids;
            Store = store;
        }

        public string Directory { get; }

        public string DatabasePath { get; }

        public MutableClock Clock { get; }

        public IncrementingIdGenerator Ids { get; }

        public SqliteExperienceStore Store { get; }

        public static async Task<StoreFixture> CreateAsync()
        {
            var directory = Path.Combine(
                Path.GetTempPath(), $"rio-experience-stage4-store-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var clock = new MutableClock(Start);
            var ids = new IncrementingIdGenerator("s4exp");
            var store = new SqliteExperienceStore(database, clock, ids);
            return new StoreFixture(directory, databasePath, clock, ids, store);
        }

        public Task EnsureScopeAsync(string scopeId) => ExecuteAsync("""
            INSERT OR IGNORE INTO MemoryScopes(
                scope_id, scope_kind, name, parent_scope_id, created_utc)
            VALUES ($id, 'user', $name, NULL, $now);
            """, ("$id", scopeId), ("$name", scopeId),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)));

        public Task InsertEntityAsync(string entityId, string scopeId) => ExecuteAsync("""
            INSERT INTO MemoryEntities(entity_id, scope_id, canonical_name, entity_kind, aliases_json)
            VALUES ($id, $scope, $name, 'topic', NULL);
            """, ("$id", entityId), ("$scope", scopeId), ("$name", entityId));

        public Task InsertArtifactAsync(string artifactId, string scopeId) => ExecuteAsync("""
            INSERT INTO Artifacts(
                artifact_id, display_name, canonical_uri, uri_kind, created_utc, scope_id,
                provenance, sensitivity, retention_class, status, existence_state, source_trust)
            VALUES (
                $id, $name, $uri, 'virtual', $now, $scope,
                'referenced', 'normal', 'long', 'active', 'unverified', 'trusted_user');
            """, ("$id", artifactId), ("$name", artifactId), ("$uri", "virtual://" + artifactId),
            ("$now", ExperiencePolicy.Format(Clock.UtcNow)), ("$scope", scopeId));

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

        public async Task<string?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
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
                    reader.GetInt64(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4)));
            }

            return results;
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
