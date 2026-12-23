using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Experience;
using Rio.Persistence;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class ExperienceStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RecordPersistsFullExperienceRelationshipsAndContentFreeAudit()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.InsertEntityAsync("entity-1", "scope-a");
        await fixture.InsertArtifactAsync("artifact-1", "scope-a");
        var started = Start.AddMinutes(-5);
        var completed = Start.AddMinutes(-1);
        var verified = Start.AddMinutes(-2);
        var draft = Draft("task-1") with
        {
            SessionId = "session-1",
            Objective = "Summarize the quarterly project status marker.",
            ObjectiveHash = ExperiencePolicy.Hash("supplied-hash-marker"),
            StartedUtc = started,
            CompletedUtc = completed,
            LastVerifiedUtc = verified,
            Outcome = ExperienceOutcome.Partial,
            ExecutionSummary = "summary marker execution.",
            OutcomeSummary = "summary marker outcome.",
            DecisionSummary = "summary marker decisions.",
            Importance = 73,
            Sensitivity = ExperienceSensitivity.Personal,
            SourceTrust = ExperienceSourceTrust.TrustedUser,
            PolicyVersion = "m1b-v1-custom",
            DerivedStale = true,
            Decisions =
            [
                new DecisionDraft
                {
                    Summary = "Chose SQLite over a document store.",
                    Rationale = "It is the approved embedded store."
                }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    SourceRef = "experience-ref-1",
                    ScopeId = "scope-a",
                    Text = "Review the generated status summary.",
                    DueUtc = Start.AddDays(1),
                    Priority = "high",
                    State = FollowUpState.Suggested,
                    DecidedBy = "user-1"
                }
            ],
            EntityIds = ["entity-1"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-1",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        };

        var created = await fixture.Store.RecordAsync(draft, CancellationToken.None);

        Assert.Equal("task-1", created.TaskId);
        Assert.Equal("session-1", created.SessionId);
        Assert.Equal("scope-a", created.ScopeId);
        Assert.Equal(draft.Objective, created.Objective);
        Assert.Equal(draft.ObjectiveHash, created.ObjectiveHash);
        Assert.Equal(Start, created.CreatedUtc);
        Assert.Equal(started, created.StartedUtc);
        Assert.Equal(completed, created.CompletedUtc);
        Assert.Equal(verified, created.LastVerifiedUtc);
        Assert.Equal(ExperienceOutcome.Partial, created.Outcome);
        Assert.Equal(draft.ExecutionSummary, created.ExecutionSummary);
        Assert.Equal(draft.OutcomeSummary, created.OutcomeSummary);
        Assert.Equal(draft.DecisionSummary, created.DecisionSummary);
        Assert.Equal(73, created.Importance);
        Assert.Equal(ExperienceSensitivity.Personal, created.Sensitivity);
        Assert.Equal(ExperienceRetentionClass.Long, created.RetentionClass);
        Assert.Equal(ExperienceStatus.Active, created.Status);
        Assert.Equal(ExperienceSourceTrust.TrustedUser, created.SourceTrust);
        Assert.Equal("m1b-v1-custom", created.PolicyVersion);
        Assert.True(created.DerivedStale);
        Assert.Matches("^[0-9a-f]{64}$", created.ContentHash);

        var decision = Assert.Single(created.Decisions);
        Assert.Equal("Chose SQLite over a document store.", decision.Summary);
        Assert.Equal("It is the approved embedded store.", decision.Rationale);
        Assert.Equal(created.ExperienceId, decision.ExperienceId);
        Assert.Equal(Start, decision.DecidedUtc);

        var followUp = Assert.Single(created.FollowUps);
        Assert.Equal(created.ExperienceId, followUp.ExperienceId);
        Assert.Equal("scope-a", followUp.ScopeId);
        Assert.Equal(FollowUpSourceKind.Experience, followUp.SourceKind);
        Assert.Equal("Review the generated status summary.", followUp.Text);
        Assert.Equal(Start.AddDays(1), followUp.DueUtc);
        Assert.Equal("high", followUp.Priority);
        Assert.Equal(FollowUpState.Suggested, followUp.State);
        Assert.Equal(Start, followUp.CreatedUtc);
        Assert.Equal(Start, followUp.UpdatedUtc);
        Assert.Equal("user-1", followUp.DecidedBy);

        var entity = Assert.Single(created.Entities);
        Assert.Equal(created.ExperienceId, entity.ExperienceId);
        Assert.Equal("entity-1", entity.EntityId);

        var artifact = Assert.Single(created.Artifacts);
        Assert.Equal(created.ExperienceId, artifact.ExperienceId);
        Assert.Equal("artifact-1", artifact.ArtifactId);
        Assert.Equal(ExperienceArtifactRole.Produced, artifact.Role);

        var createdAudit = Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
        Assert.Equal("experience.created:task-1", createdAudit.EventKey);
        Assert.Contains(created.ExperienceId, createdAudit.DetailsJson, StringComparison.Ordinal);
        Assert.Contains(draft.ObjectiveHash, createdAudit.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("partial", createdAudit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Summarize the quarterly", createdAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("summary marker", createdAudit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Chose SQLite", createdAudit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Review the generated", createdAudit.DetailsJson,
            StringComparison.Ordinal);

        var attemptAudit = Assert.Single(
            await fixture.ReadAuditRowsAsync("experience.creation_attempt"));
        Assert.Equal("experience.creation_attempt:attempt-1", attemptAudit.EventKey);
        Assert.DoesNotContain("Summarize the quarterly", attemptAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("summary marker", attemptAudit.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryTerminalOutcomeIsPersistedAndObjectiveHashDefaultsToExactTextHash()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var outcomes = new[]
        {
            ExperienceOutcome.Succeeded,
            ExperienceOutcome.Failed,
            ExperienceOutcome.Canceled,
            ExperienceOutcome.Interrupted,
            ExperienceOutcome.Partial
        };
        var index = 0;
        foreach (var outcome in outcomes)
        {
            index++;
            var objective = $"Objective marker {index}.";
            fixture.Clock.UtcNow = Start.AddMinutes(index);
            var created = await fixture.Store.RecordAsync(
                Draft($"task-outcome-{index}") with { Outcome = outcome, Objective = objective },
                CancellationToken.None);

            Assert.Equal(outcome, created.Outcome);
            Assert.Equal(ExperiencePolicy.Hash(objective), created.ObjectiveHash);
            var loaded = await fixture.Store.GetAsync(created.ExperienceId, "scope-a",
                CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal(outcome, loaded.Outcome);
        }

        Assert.Equal(5, (await fixture.ReadAuditRowsAsync("experience.created")).Count);
    }

    [Fact]
    public async Task RecordIsIdempotentForTaskAcrossAttemptIdsAndChildrenAreNotDuplicated()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.InsertEntityAsync("entity-1", "scope-a");
        await fixture.InsertArtifactAsync("artifact-1", "scope-a");
        var firstDraft = Draft("task-1") with
        {
            Outcome = ExperienceOutcome.Succeeded,
            ExecutionSummary = "Original execution summary.",
            Decisions = [new DecisionDraft { Summary = "Original decision." }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Original follow-up.",
                    Priority = "normal"
                }
            ],
            EntityIds = ["entity-1"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-1",
                    Role = ExperienceArtifactRole.Referenced
                }
            ]
        };

        var first = await fixture.Store.RecordAsync(firstDraft, CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(5);
        var retry = await fixture.Store.RecordAsync(firstDraft with
        {
            AttemptId = "attempt-2",
            Outcome = ExperienceOutcome.Failed,
            ExecutionSummary = "Replacement summary must not overwrite.",
            Decisions = [new DecisionDraft { Summary = "Replacement decision." }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Replacement follow-up.",
                    Priority = "normal"
                }
            ]
        }, CancellationToken.None);

        Assert.Equal(first.ExperienceId, retry.ExperienceId);
        Assert.Equal(ExperienceOutcome.Succeeded, retry.Outcome);
        Assert.Equal("Original execution summary.", retry.ExecutionSummary);
        Assert.Equal(Start, retry.CreatedUtc);
        Assert.Equal("Original decision.", Assert.Single(retry.Decisions).Summary);
        Assert.Equal("Original follow-up.", Assert.Single(retry.FollowUps).Text);
        Assert.Equal(1, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal(1, await fixture.CountAsync("ExperienceDecisions", "experience_id",
            first.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("FollowUps", "experience_id", first.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("ExperienceEntities", "experience_id",
            first.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("ExperienceArtifacts", "experience_id",
            first.ExperienceId));

        var third = await fixture.Store.RecordAsync(firstDraft with
        {
            AttemptId = "attempt-3",
            Outcome = ExperienceOutcome.Canceled
        }, CancellationToken.None);
        Assert.Equal(first.ExperienceId, third.ExperienceId);

        _ = await fixture.Store.RecordAsync(firstDraft with { AttemptId = "attempt-2" },
            CancellationToken.None);

        var createdAudit = Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
        Assert.Equal("experience.created:task-1", createdAudit.EventKey);
        var attempts = await fixture.ReadAuditRowsAsync("experience.creation_attempt");
        Assert.Single(attempts);
        Assert.Equal("experience.creation_attempt:attempt-1", attempts[0].EventKey);
        var retries = await fixture.ReadAuditRowsAsync("experience.creation_retry");
        Assert.Equal(2, retries.Count);
        Assert.Contains(retries, row => row.EventKey == "experience.creation_retry:attempt-2");
        Assert.Contains(retries, row => row.EventKey == "experience.creation_retry:attempt-3");
    }

    [Fact]
    public async Task IdentityMismatchAuditsOnlyHashesAndTimestampsWithoutReplacingOriginal()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var original = await fixture.Store.RecordAsync(
            Draft("task-1") with { Objective = "Original objective marker." },
            CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(2);
        var editedHash = ExperiencePolicy.Hash("Edited objective marker.");

        var mismatch = await fixture.Store.RecordAsync(
            Draft("task-1") with
            {
                Objective = "Edited objective marker.",
                AttemptId = "attempt-2"
            }, CancellationToken.None);

        Assert.Equal(original.ExperienceId, mismatch.ExperienceId);
        Assert.Equal("Original objective marker.", mismatch.Objective);
        Assert.Equal("Original objective marker.",
            (await fixture.Store.GetAsync(original.ExperienceId, "scope-a",
                CancellationToken.None))!.Objective);

        var auditRows = await fixture.ReadAuditRowsAsync("experience.identity_mismatch");
        var mismatchAudit = Assert.Single(auditRows);
        Assert.Equal($"experience.identity_mismatch:task-1:{editedHash}", mismatchAudit.EventKey);
        using (var document = JsonDocument.Parse(mismatchAudit.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal(original.ObjectiveHash,
                root.GetProperty("expectedObjectiveHash").GetString());
            Assert.Equal(editedHash, root.GetProperty("observedObjectiveHash").GetString());
            var propertyNames = root.EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "expectedObjectiveHash", "observedObjectiveHash", "timestamp" },
                propertyNames);
        }

        Assert.DoesNotContain("Original objective marker", mismatchAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Edited objective marker", mismatchAudit.DetailsJson,
            StringComparison.Ordinal);

        _ = await fixture.Store.RecordAsync(
            Draft("task-1") with
            {
                Objective = "Edited objective marker.",
                AttemptId = "attempt-3"
            }, CancellationToken.None);
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.identity_mismatch"));

        _ = await fixture.Store.RecordAsync(
            Draft("task-1") with
            {
                Objective = "A third objective marker.",
                AttemptId = "attempt-4"
            }, CancellationToken.None);
        Assert.Equal(2, (await fixture.ReadAuditRowsAsync("experience.identity_mismatch")).Count);
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
    }

    [Fact]
    public async Task RecordRequiresExistingScopeAndSameScopeRelationshipsAndRollsBackOnFailure()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.RecordAsync(Draft("task-1", "missing-scope"), CancellationToken.None));
        Assert.Equal(0, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal(0, await fixture.CountAllAsync("AuditEvents"));

        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertEntityAsync("entity-b", "scope-b");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-b", "scope-b");

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-1") with { EntityIds = ["entity-missing"] },
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-1") with { EntityIds = ["entity-b"] },
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-1") with
            {
                Artifacts =
                [
                    new ExperienceArtifactLinkDraft
                    {
                        ArtifactId = "artifact-b",
                        Role = ExperienceArtifactRole.Produced
                    }
                ]
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-1") with
            {
                Artifacts =
                [
                    new ExperienceArtifactLinkDraft
                    {
                        ArtifactId = "artifact-missing",
                        Role = ExperienceArtifactRole.Produced
                    }
                ]
            }, CancellationToken.None));

        Assert.Equal(0, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal(0, await fixture.CountAllAsync("ExperienceDecisions"));
        Assert.Equal(0, await fixture.CountAllAsync("FollowUps"));
        Assert.Equal(0, await fixture.CountAllAsync("ExperienceEntities"));
        Assert.Equal(0, await fixture.CountAllAsync("ExperienceArtifacts"));
        Assert.Equal(0, await fixture.CountAllAsync("AuditEvents"));
        Assert.Equal(2, await fixture.CountAllAsync("Artifacts"));

        var created = await fixture.Store.RecordAsync(Draft("task-1") with
        {
            EntityIds = ["entity-a"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        }, CancellationToken.None);
        Assert.Equal("entity-a", Assert.Single(created.Entities).EntityId);
        Assert.Equal("artifact-a", Assert.Single(created.Artifacts).ArtifactId);

        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.RecordAsync(Draft("task-1", "scope-b"), CancellationToken.None));
        Assert.Equal(1, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
    }

    [Fact]
    public async Task QueriesAndMutationsRequireExistingScopeAndDoNotLeakAcrossScopes()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        var created = await fixture.Store.RecordAsync(Draft("task-1"),
            CancellationToken.None);

        Assert.Null(await fixture.Store.GetAsync(created.ExperienceId, "scope-b",
            CancellationToken.None));
        Assert.Null(await fixture.Store.FindByTaskAsync("task-1", "scope-b",
            CancellationToken.None));
        Assert.Equal(created.ExperienceId,
            (await fixture.Store.GetAsync(created.ExperienceId, "scope-a",
                CancellationToken.None))!.ExperienceId);
        Assert.Equal(created.ExperienceId,
            (await fixture.Store.FindByTaskAsync("task-1", "scope-a",
                CancellationToken.None))!.ExperienceId);
        Assert.Null(await fixture.Store.GetAsync("missing-experience", "scope-a",
            CancellationToken.None));
        Assert.Null(await fixture.Store.FindByTaskAsync("missing-task", "scope-a",
            CancellationToken.None));

        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.GetAsync(created.ExperienceId, "missing-scope", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.FindByTaskAsync("task-1", "missing-scope", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.GetAsync("", "scope-a", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.FindByTaskAsync("task-1", "", CancellationToken.None));

        var decisionDraft = new DecisionDraft { Summary = "Scoped decision." };
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.AddDecisionAsync(created.ExperienceId, "scope-b", decisionDraft,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.AddDecisionAsync("missing-experience", "scope-a", decisionDraft,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.AddFollowUpAsync(created.ExperienceId, "scope-b",
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-b",
                    Text = "Wrong scope follow-up.",
                    Priority = "normal"
                }, CancellationToken.None));
        Assert.Equal(0, await fixture.CountAllAsync("ExperienceDecisions"));
        Assert.Equal(0, await fixture.CountAllAsync("FollowUps"));
        Assert.Null(await fixture.Store.GetAsync(created.ExperienceId, "scope-b",
            CancellationToken.None));
    }

    [Fact]
    public async Task FindSimilarReturnsNonUniqueObjectiveHashCandidatesWithinScopeAndLimit()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        const string objective = "Identical objective marker.";
        var hash = ExperiencePolicy.Hash(objective);

        fixture.Clock.UtcNow = Start;
        var first = await fixture.Store.RecordAsync(Draft("task-1", "scope-a", objective),
            CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(1);
        var second = await fixture.Store.RecordAsync(Draft("task-2", "scope-a", objective),
            CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(2);
        var otherScope = await fixture.Store.RecordAsync(Draft("task-3", "scope-b", objective),
            CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(3);
        var different = await fixture.Store.RecordAsync(
            Draft("task-4", "scope-a", "Different objective marker."), CancellationToken.None);

        Assert.Equal(hash, first.ObjectiveHash);
        Assert.Equal(hash, second.ObjectiveHash);
        Assert.NotEqual(first.ExperienceId, second.ExperienceId);
        Assert.NotEqual(hash, different.ObjectiveHash);

        var candidates = await fixture.Store.FindSimilarAsync(hash, "scope-a", 50,
            CancellationToken.None);
        Assert.Equal(new[] { second.ExperienceId, first.ExperienceId },
            candidates.Select(item => item.ExperienceId).ToArray());

        var limited = await fixture.Store.FindSimilarAsync(hash, "scope-a", 1,
            CancellationToken.None);
        Assert.Equal(second.ExperienceId, Assert.Single(limited).ExperienceId);

        var inOtherScope = await fixture.Store.FindSimilarAsync(hash, "scope-b", 50,
            CancellationToken.None);
        Assert.Equal(otherScope.ExperienceId, Assert.Single(inOtherScope).ExperienceId);

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.FindSimilarAsync("not-a-hash", "scope-a", 50, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.FindSimilarAsync(hash, "", 50, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.FindSimilarAsync(hash, "scope-a", 0, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.FindSimilarAsync(hash, "scope-a", ExperiencePolicy.MaximumListLimit + 1,
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.FindSimilarAsync(hash, "missing-scope", 50, CancellationToken.None));
    }

    [Fact]
    public async Task DecisionsAndFollowUpsPersistWithBoundsAndDoNotConvertPendingSteps()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertPendingTaskStepAsync("task-1", "step-1");
        var experience = await fixture.Store.RecordAsync(Draft("task-1"),
            CancellationToken.None);
        Assert.Equal(0, await fixture.CountAsync("FollowUps", "scope_id", "scope-a"));
        Assert.Equal(1, await fixture.CountAllAsync("TaskSteps"));

        var decision = await fixture.Store.AddDecisionAsync(experience.ExperienceId, "scope-a",
            new DecisionDraft
            {
                Summary = "Chose SQLite over a document store.",
                Rationale = "It is the approved embedded store."
            }, CancellationToken.None);
        Assert.Equal(experience.ExperienceId, decision.ExperienceId);
        Assert.Equal(Start, decision.DecidedUtc);

        fixture.Clock.UtcNow = Start.AddMinutes(1);
        var followUp = await fixture.Store.AddFollowUpAsync(experience.ExperienceId, "scope-a",
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Obligation,
                SourceRef = "obligation-ref",
                ScopeId = "scope-a",
                Text = "Review the result with the owner.",
                DueUtc = Start.AddDays(2),
                Priority = "urgent",
                State = FollowUpState.Accepted,
                DecidedBy = "user-1"
            }, CancellationToken.None);
        Assert.Equal(experience.ExperienceId, followUp.ExperienceId);
        Assert.Equal("scope-a", followUp.ScopeId);
        Assert.Equal(FollowUpSourceKind.Obligation, followUp.SourceKind);
        Assert.Equal("obligation-ref", followUp.SourceRef);
        Assert.Equal(Start.AddDays(2), followUp.DueUtc);
        Assert.Equal("urgent", followUp.Priority);
        Assert.Equal(FollowUpState.Accepted, followUp.State);
        Assert.Equal("user-1", followUp.DecidedBy);
        Assert.Equal(Start.AddMinutes(1), followUp.CreatedUtc);
        Assert.Equal(Start.AddMinutes(1), followUp.UpdatedUtc);

        var loaded = await fixture.Store.GetAsync(experience.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(loaded);
        var loadedDecision = Assert.Single(loaded.Decisions);
        Assert.Equal(decision.DecisionId, loadedDecision.DecisionId);
        var loadedFollowUp = Assert.Single(loaded.FollowUps);
        Assert.Equal(followUp.FollowUpId, loadedFollowUp.FollowUpId);

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.AddFollowUpAsync(experience.ExperienceId, "scope-a",
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-b",
                    Text = "Scoped to another scope.",
                    Priority = "normal"
                }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.AddDecisionAsync(experience.ExperienceId, "scope-a",
                new DecisionDraft
                {
                    Summary = new string('a', ExperiencePolicy.MaximumSummaryBytes + 1)
                }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.AddDecisionAsync(experience.ExperienceId, "scope-a",
                new DecisionDraft { Summary = "password = \"correct-horse-battery\"" },
                CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.AddFollowUpAsync(experience.ExperienceId, "scope-a",
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Follow up with Bearer abcdefghijklmnopqrstuvwxyz123456",
                    Priority = "normal"
                }, CancellationToken.None));
        Assert.Equal(1, await fixture.CountAllAsync("ExperienceDecisions"));
        Assert.Equal(1, await fixture.CountAllAsync("FollowUps"));
    }

    [Fact]
    public async Task SearchFiltersBeforePaginationOrdersDeterministicallyAndRejectsTokenReuse()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertEntityAsync("entity-b", "scope-b");

        fixture.Clock.UtcNow = Start;
        var first = await fixture.Store.RecordAsync(
            Draft("task-1", "scope-a", "First objective.") with
            {
                Outcome = ExperienceOutcome.Succeeded,
                EntityIds = ["entity-a"]
            }, CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(1);
        var second = await fixture.Store.RecordAsync(
            Draft("task-2", "scope-a", "Second objective.") with
            {
                Outcome = ExperienceOutcome.Failed
            }, CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(2);
        var third = await fixture.Store.RecordAsync(
            Draft("task-3", "scope-a", "Third objective.") with
            {
                Outcome = ExperienceOutcome.Succeeded,
                EntityIds = ["entity-a"]
            }, CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(3);
        var otherScope = await fixture.Store.RecordAsync(
            Draft("task-4", "scope-b", "Fourth objective.") with
            {
                Outcome = ExperienceOutcome.Succeeded,
                EntityIds = ["entity-b"]
            }, CancellationToken.None);

        var page1 = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            Limit = 2
        }, CancellationToken.None);
        Assert.Equal(new[] { third.ExperienceId, second.ExperienceId },
            page1.Items.Select(item => item.ExperienceId).ToArray());
        Assert.NotNull(page1.ContinuationToken);
        var page2 = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            Limit = 2,
            ContinuationToken = page1.ContinuationToken
        }, CancellationToken.None);
        var lastHit = Assert.Single(page2.Items);
        Assert.Equal(first.ExperienceId, lastHit.ExperienceId);
        Assert.Equal(first.TaskId, lastHit.TaskId);
        Assert.Equal(first.ScopeId, lastHit.ScopeId);
        Assert.Equal(first.Objective, lastHit.Objective);
        Assert.Equal(first.ObjectiveHash, lastHit.ObjectiveHash);
        Assert.Null(page2.ContinuationToken);

        var succeeded = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            Outcome = ExperienceOutcome.Succeeded
        }, CancellationToken.None);
        Assert.Equal(new[] { third.ExperienceId, first.ExperienceId },
            succeeded.Items.Select(item => item.ExperienceId).ToArray());

        var entityPage1 = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            EntityId = "entity-a",
            Limit = 1
        }, CancellationToken.None);
        Assert.Equal(third.ExperienceId, Assert.Single(entityPage1.Items).ExperienceId);
        Assert.NotNull(entityPage1.ContinuationToken);
        var entityPage2 = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            EntityId = "entity-a",
            Limit = 1,
            ContinuationToken = entityPage1.ContinuationToken
        }, CancellationToken.None);
        Assert.Equal(first.ExperienceId, Assert.Single(entityPage2.Items).ExperienceId);
        Assert.Null(entityPage2.ContinuationToken);

        var dateRange = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-a",
            CreatedFromUtc = Start.AddMinutes(1),
            CreatedToUtc = Start.AddMinutes(1)
        }, CancellationToken.None);
        Assert.Equal(second.ExperienceId, Assert.Single(dateRange.Items).ExperienceId);

        var otherScopePage = await fixture.Store.SearchAsync(new ExperienceQuery
        {
            ScopeId = "scope-b"
        }, CancellationToken.None);
        Assert.Equal(otherScope.ExperienceId, Assert.Single(otherScopePage.Items).ExperienceId);

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchAsync(new ExperienceQuery
            {
                ScopeId = "scope-b",
                Limit = 2,
                ContinuationToken = page1.ContinuationToken
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchAsync(new ExperienceQuery
            {
                ScopeId = "scope-a",
                Outcome = ExperienceOutcome.Failed,
                Limit = 2,
                ContinuationToken = page1.ContinuationToken
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchAsync(new ExperienceQuery
            {
                ScopeId = "scope-a",
                ContinuationToken = "not-base64"
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.SearchAsync(new ExperienceQuery
            {
                ScopeId = "scope-a",
                Limit = 0
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.SearchAsync(new ExperienceQuery { ScopeId = "missing-scope" },
                CancellationToken.None));
    }

    [Fact]
    public async Task DeletionRemovesOwnedRowsPreservesArtifactsAndFlagsOnlyDerivedMemory()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");

        var experience = await fixture.Store.RecordAsync(Draft("task-1") with
        {
            Objective = "Deletion objective marker.",
            ExecutionSummary = "Deletion execution summary marker.",
            OutcomeSummary = "Deletion outcome summary marker.",
            DecisionSummary = "Deletion decision summary marker.",
            Decisions =
            [
                new DecisionDraft
                {
                    Summary = "Deletion decision marker.",
                    Rationale = "Deletion rationale marker."
                }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Deletion follow-up marker.",
                    Priority = "normal"
                }
            ],
            EntityIds = ["entity-a"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        }, CancellationToken.None);
        var retained = await fixture.Store.RecordAsync(Draft("task-2") with
        {
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Referenced
                }
            ]
        }, CancellationToken.None);

        await fixture.InsertMemoryRowAsync("memory-task", "scope-a", "task_outcome", "task-1",
            "memory task marker");
        await fixture.InsertMemoryRowAsync("memory-experience", "scope-a", "task_outcome",
            experience.ExperienceId, "memory experience marker");
        await fixture.InsertMemoryRowAsync("memory-unrelated-kind", "scope-a", "user_explicit",
            "task-1", "memory unrelated kind marker");
        await fixture.InsertMemoryRowAsync("memory-other-task", "scope-a", "task_outcome",
            "task-other", "memory other task marker");
        await fixture.InsertMemoryRowAsync("memory-other-scope", "scope-b", "task_outcome",
            "task-1", "memory other scope marker");
        await fixture.InsertProactiveFollowUpAsync("follow-proactive", "scope-a",
            "Proactive follow-up marker.");
        await fixture.InsertEmbeddingAsync("embed-exp", "experience", experience.ExperienceId);
        await fixture.InsertEmbeddingAsync("embed-retained", "experience", retained.ExperienceId);
        await fixture.InsertSearchRowAsync("experience", experience.ExperienceId,
            "experience index marker");
        await fixture.InsertSearchRowAsync("experience", retained.ExperienceId,
            "retained index marker");

        fixture.Clock.UtcNow = Start.AddMinutes(9);
        var result = await fixture.Store.DeleteAsync(experience.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);

        Assert.False(result.AlreadyDeleted);
        Assert.Equal(experience.ExperienceId, result.ExperienceId);
        Assert.Equal("scope-a", result.ScopeId);
        Assert.Equal("task-1", result.TaskId);
        Assert.Equal(ExperienceOutcome.Succeeded, result.Outcome);
        Assert.Equal("experience.delete:delete-op-1", result.TombstoneId);

        Assert.Null(await fixture.Store.GetAsync(experience.ExperienceId, "scope-a",
            CancellationToken.None));
        Assert.Null(await fixture.Store.FindByTaskAsync("task-1", "scope-a",
            CancellationToken.None));
        Assert.Equal(2, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal("1", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM TaskExperiences WHERE status<>'deleted';"));
        Assert.Equal("deleted", await fixture.ScalarAsync(
            "SELECT status FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("", await fixture.ScalarAsync(
            "SELECT objective FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT execution_summary FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT outcome_summary FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT decision_summary FROM TaskExperiences WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal(0, await fixture.CountAsync("ExperienceDecisions", "experience_id",
            experience.ExperienceId));
        Assert.Equal(0, await fixture.CountAsync("FollowUps", "experience_id",
            experience.ExperienceId));
        Assert.Equal(0, await fixture.CountAsync("ExperienceEntities", "experience_id",
            experience.ExperienceId));
        Assert.Equal(0, await fixture.CountAsync("ExperienceArtifacts", "experience_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountAllAsync("Artifacts"));
        Assert.Equal(1, await fixture.CountAsync("ExperienceArtifacts", "experience_id",
            retained.ExperienceId));
        var retainedRead = await fixture.Store.GetAsync(retained.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(retainedRead);
        Assert.Equal("artifact-a", Assert.Single(retainedRead.Artifacts).ArtifactId);

        var memoryTask = await fixture.ReadMemoryRowAsync("memory-task");
        Assert.Equal("source_deleted", memoryTask.SourceState);
        Assert.Equal("memory task marker", memoryTask.Content);
        Assert.Equal("source_deleted",
            (await fixture.ReadMemoryRowAsync("memory-experience")).SourceState);
        Assert.Equal("active",
            (await fixture.ReadMemoryRowAsync("memory-unrelated-kind")).SourceState);
        Assert.Equal("active",
            (await fixture.ReadMemoryRowAsync("memory-other-task")).SourceState);
        Assert.Equal("active",
            (await fixture.ReadMemoryRowAsync("memory-other-scope")).SourceState);
        Assert.Equal(0, await fixture.CountAsync("Embeddings", "owner_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("Embeddings", "owner_id",
            retained.ExperienceId));
        Assert.Equal(0, await fixture.CountSearchRowsAsync("experience", experience.ExperienceId));
        Assert.Equal(1, await fixture.CountSearchRowsAsync("experience", retained.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("FollowUps", "follow_up_id", "follow-proactive"));
        Assert.Equal("Proactive follow-up marker.",
            await fixture.ScalarAsync(
                "SELECT text FROM FollowUps WHERE follow_up_id='follow-proactive';"));
        Assert.Equal(0, await fixture.ForeignKeyViolationCountAsync());

        var deletionAudit = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Equal("experience.delete:delete-op-1", deletionAudit.EventKey);
        Assert.Contains(experience.ExperienceId, deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.Contains(experience.ContentHash, deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.Contains("user_request", deletionAudit.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion objective marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion execution summary marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion outcome summary marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion decision", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Deletion follow-up marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("memory task marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        Assert.DoesNotContain("memory experience marker", deletionAudit.DetailsJson,
            StringComparison.Ordinal);
        using (var document = JsonDocument.Parse(deletionAudit.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal(1, root.GetProperty("decisionsDeleted").GetInt64());
            Assert.Equal(1, root.GetProperty("followUpsDeleted").GetInt64());
            Assert.Equal(1, root.GetProperty("entityLinksDeleted").GetInt64());
            Assert.Equal(1, root.GetProperty("artifactLinksDeleted").GetInt64());
            Assert.Equal(1, root.GetProperty("embeddingsDeleted").GetInt64());
            Assert.Equal(2, root.GetProperty("memoryMarkedSourceDeleted").GetInt64());
        }

        var allAudit = await fixture.ReadAllAuditRowsAsync();
        Assert.All(allAudit, row =>
        {
            Assert.DoesNotContain("Deletion objective marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deletion follow-up marker", row.DetailsJson,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DeletionIsIdempotentByOperationIdAndRejectsReusedIdsWithDifferentParameters()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        var first = await fixture.Store.RecordAsync(Draft("task-1"),
            CancellationToken.None);
        var second = await fixture.Store.RecordAsync(Draft("task-2"),
            CancellationToken.None);

        var deleted = await fixture.Store.DeleteAsync(first.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);
        var repeated = await fixture.Store.DeleteAsync(first.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);

        Assert.False(deleted.AlreadyDeleted);
        Assert.True(repeated.AlreadyDeleted);
        Assert.Equal(deleted.ExperienceId, repeated.ExperienceId);
        Assert.Equal(deleted.ScopeId, repeated.ScopeId);
        Assert.Equal(deleted.TaskId, repeated.TaskId);
        Assert.Equal(deleted.Outcome, repeated.Outcome);
        Assert.Equal(deleted.TombstoneId, repeated.TombstoneId);
        var deletionAudit = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));

        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-a", "delete-op-1",
                "retention_expired", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-a", "delete-op-1",
                "user_request", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-b", "delete-op-1",
                "user_request", CancellationToken.None));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Contains(deletionAudit.EventKey!, await fixture.ScalarListAsync(
            "SELECT event_key FROM AuditEvents WHERE event_type='experience.deleted';"));
        Assert.NotNull(await fixture.Store.GetAsync(second.ExperienceId, "scope-a",
            CancellationToken.None));

        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-a", "delete-op-2",
                "user_request", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-b", "delete-op-2",
                "user_request", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "missing-scope", "delete-op-2",
                "user_request", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-a", "bad operation",
                "user_request", CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-a", "delete-op-2",
                "Upper", CancellationToken.None));
        Assert.NotNull(await fixture.Store.GetAsync(second.ExperienceId, "scope-a",
            CancellationToken.None));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
    }

    [Fact]
    public async Task DeletedTaskIdentityCannotBeRecreatedAndDeletedContentIsScrubbed()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        var original = await fixture.Store.RecordAsync(Draft("task-1") with
        {
            SessionId = "session-deleted",
            Objective = "Deleted objective marker.",
            ExecutionSummary = "Deleted execution summary marker.",
            OutcomeSummary = "Deleted outcome summary marker.",
            DecisionSummary = "Deleted decision summary marker.",
            StartedUtc = Start.AddMinutes(-2),
            CompletedUtc = Start.AddMinutes(-1),
            LastVerifiedUtc = Start.AddMinutes(-1),
            Decisions =
            [
                new DecisionDraft
                {
                    Summary = "Deleted decision marker.",
                    Rationale = "Deleted rationale marker."
                }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Deleted follow-up marker.",
                    Priority = "normal"
                }
            ]
        }, CancellationToken.None);
        var deletion = await fixture.Store.DeleteAsync(original.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);
        Assert.False(deletion.AlreadyDeleted);
        var createdBefore = Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
        var deletionBefore = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        var allAuditCountBefore = (await fixture.ReadAllAuditRowsAsync()).Count;

        var recreatingDraft = Draft("task-1") with
        {
            AttemptId = "attempt-after-delete",
            Objective = "Recreated objective marker.",
            ExecutionSummary = "Recreated summary marker."
        };
        await Assert.ThrowsAsync<ExperienceDeletedException>(() =>
            fixture.Store.RecordAsync(recreatingDraft, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceNotFoundException>(() =>
            fixture.Store.RecordAsync(Draft("task-1", "scope-b") with
            {
                AttemptId = "attempt-other-scope"
            }, CancellationToken.None));

        Assert.Equal(1, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM TaskExperiences WHERE status<>'deleted';"));
        Assert.Equal("deleted", await fixture.ScalarAsync(
            "SELECT status FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Equal("", await fixture.ScalarAsync(
            "SELECT objective FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Equal("", await fixture.ScalarAsync(
            "SELECT objective_hash FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Equal("", await fixture.ScalarAsync(
            "SELECT content_hash FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT session_id FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT execution_summary FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT outcome_summary FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT decision_summary FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT started_utc FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT completed_utc FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Null(await fixture.ScalarAsync(
            "SELECT last_verified_utc FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Equal("0", await fixture.ScalarAsync(
            "SELECT importance FROM TaskExperiences WHERE task_id='task-1';"));
        Assert.Equal(0, await fixture.CountAllAsync("ExperienceDecisions"));
        Assert.Equal(0, await fixture.CountAllAsync("FollowUps"));

        var createdAfter = Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
        Assert.Equal(createdBefore.EventId, createdAfter.EventId);
        Assert.Equal("experience.created:task-1", createdAfter.EventKey);
        Assert.Equal(allAuditCountBefore, (await fixture.ReadAllAuditRowsAsync()).Count);
        Assert.Empty(await fixture.ReadAuditRowsAsync("experience.creation_retry"));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.creation_attempt"));
        Assert.Empty(await fixture.ReadAuditRowsAsync("experience.identity_mismatch"));
        var deletionAfter = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Equal(deletionBefore.EventId, deletionAfter.EventId);
        Assert.Equal(deletionBefore.DetailsJson, deletionAfter.DetailsJson);

        var unrelated = await fixture.Store.RecordAsync(Draft("task-2"), CancellationToken.None);
        Assert.Equal("task-2", unrelated.TaskId);
        Assert.Equal(2, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal("1", await fixture.ScalarAsync(
            "SELECT COUNT(*) FROM TaskExperiences WHERE status<>'deleted';"));
        Assert.Equal(2, (await fixture.ReadAuditRowsAsync("experience.created")).Count);

        var allAudit = await fixture.ReadAllAuditRowsAsync();
        foreach (var row in allAudit)
        {
            Assert.DoesNotContain("Deleted objective marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted execution summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted outcome summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted decision summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted decision marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted rationale marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Deleted follow-up marker", row.DetailsJson,
                StringComparison.Ordinal);
            if (row.EventType == "experience.deleted")
            {
                Assert.Contains(original.ContentHash, row.DetailsJson, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain(original.ContentHash, row.DetailsJson,
                    StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task DeletionConflictsAreAuditedIdempotentlyWithoutChangingTombstone()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.EnsureScopeAsync("scope-b");
        var first = await fixture.Store.RecordAsync(Draft("task-1") with
        {
            Objective = "Conflict objective marker one.",
            ExecutionSummary = "Conflict execution summary marker.",
            OutcomeSummary = "Conflict outcome summary marker.",
            DecisionSummary = "Conflict decision summary marker.",
            Decisions = [new DecisionDraft { Summary = "Conflict decision marker." }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Conflict follow-up marker.",
                    Priority = "normal"
                }
            ]
        }, CancellationToken.None);
        var second = await fixture.Store.RecordAsync(Draft("task-2") with
        {
            Objective = "Conflict objective marker two."
        }, CancellationToken.None);

        var deleted = await fixture.Store.DeleteAsync(first.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);
        Assert.False(deleted.AlreadyDeleted);
        var tombstoneBefore = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Empty(await fixture.ReadAuditRowsAsync("experience.delete_conflict"));

        // Different reason code.
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-a", "delete-op-1",
                "retention_expired", CancellationToken.None));
        var reasonConflict = Assert.Single(
            await fixture.ReadAuditRowsAsync("experience.delete_conflict"));
        Assert.StartsWith("experience.delete_conflict:delete-op-1:", reasonConflict.EventKey,
            StringComparison.Ordinal);
        using (var document = JsonDocument.Parse(reasonConflict.DetailsJson))
        {
            var root = document.RootElement;
            Assert.Equal("operation_id_conflict",
                root.GetProperty("classification").GetString());
            Assert.Equal("delete-op-1", root.GetProperty("operationId").GetString());
            Assert.Equal(first.ExperienceId, root.GetProperty("experienceId").GetString());
            Assert.Equal("scope-a", root.GetProperty("scopeId").GetString());
            Assert.Equal("experience.delete:delete-op-1",
                root.GetProperty("tombstoneId").GetString());
            var fingerprint = root.GetProperty("requestFingerprint").GetString()!;
            Assert.Matches("^[0-9a-f]{64}$", fingerprint);
            Assert.Equal($"experience.delete_conflict:delete-op-1:{fingerprint}",
                reasonConflict.EventKey);
            _ = ExperiencePolicy.Parse(root.GetProperty("timestamp").GetString()!);
            var propertyNames = root.EnumerateObject().Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[]
            {
                "classification", "experienceId", "operationId", "requestFingerprint",
                "scopeId", "timestamp", "tombstoneId"
            }, propertyNames);
        }

        // Identical conflict retry is idempotent even when attempted at a later clock time.
        fixture.Clock.UtcNow = Start.AddMinutes(7);
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-a", "delete-op-1",
                "retention_expired", CancellationToken.None));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.delete_conflict"));

        // Different experience ID.
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-a", "delete-op-1",
                "user_request", CancellationToken.None));
        // Different scope.
        await Assert.ThrowsAsync<ExperienceOperationIdConflictException>(() =>
            fixture.Store.DeleteAsync(first.ExperienceId, "scope-b", "delete-op-1",
                "user_request", CancellationToken.None));
        var conflicts = await fixture.ReadAuditRowsAsync("experience.delete_conflict");
        Assert.Equal(3, conflicts.Count);
        Assert.Equal(3, conflicts.Select(row => row.EventKey).Distinct(StringComparer.Ordinal)
            .Count());
        var conflictTargets = new List<(string ExperienceId, string ScopeId)>();
        foreach (var row in conflicts)
        {
            using var document = JsonDocument.Parse(row.DetailsJson);
            var root = document.RootElement;
            Assert.Equal("operation_id_conflict",
                root.GetProperty("classification").GetString());
            Assert.Equal("delete-op-1", root.GetProperty("operationId").GetString());
            Assert.Equal("experience.delete:delete-op-1",
                root.GetProperty("tombstoneId").GetString());
            Assert.Matches("^[0-9a-f]{64}$",
                root.GetProperty("requestFingerprint").GetString());
            _ = ExperiencePolicy.Parse(root.GetProperty("timestamp").GetString()!);
            conflictTargets.Add((root.GetProperty("experienceId").GetString()!,
                root.GetProperty("scopeId").GetString()!));
        }

        Assert.Contains((first.ExperienceId, "scope-a"), conflictTargets);
        Assert.Contains((second.ExperienceId, "scope-a"), conflictTargets);
        Assert.Contains((first.ExperienceId, "scope-b"), conflictTargets);

        var tombstoneAfter = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Equal(tombstoneBefore.EventId, tombstoneAfter.EventId);
        Assert.Equal(tombstoneBefore.EventKey, tombstoneAfter.EventKey);
        Assert.Equal(tombstoneBefore.DetailsJson, tombstoneAfter.DetailsJson);
        Assert.NotNull(await fixture.Store.GetAsync(second.ExperienceId, "scope-a",
            CancellationToken.None));
        Assert.Null(await fixture.Store.GetAsync(first.ExperienceId, "scope-a",
            CancellationToken.None));
        var replay = await fixture.Store.DeleteAsync(first.ExperienceId, "scope-a",
            "delete-op-1", "user_request", CancellationToken.None);
        Assert.True(replay.AlreadyDeleted);
        Assert.Equal(3, (await fixture.ReadAuditRowsAsync("experience.delete_conflict")).Count);

        foreach (var row in await fixture.ReadAllAuditRowsAsync())
        {
            Assert.DoesNotContain("Conflict objective marker one", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict objective marker two", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict execution summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict outcome summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict decision summary marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict decision marker", row.DetailsJson,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Conflict follow-up marker", row.DetailsJson,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DeletionConflictAuditFailureIsNotSilentlyIgnored()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var first = await fixture.Store.RecordAsync(Draft("task-1"), CancellationToken.None);
        var second = await fixture.Store.RecordAsync(Draft("task-2"), CancellationToken.None);
        await fixture.Store.DeleteAsync(first.ExperienceId, "scope-a", "delete-op-1",
            "user_request", CancellationToken.None);
        var tombstoneBefore = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        await fixture.ExecuteAsync("""
            CREATE TRIGGER fail_conflict_audit
            BEFORE INSERT ON AuditEvents
            WHEN NEW.event_type = 'experience.delete_conflict'
            BEGIN
                SELECT RAISE(ABORT, 'simulated conflict audit failure');
            END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() =>
            fixture.Store.DeleteAsync(second.ExperienceId, "scope-a", "delete-op-1",
                "user_request", CancellationToken.None));

        var tombstoneAfter = Assert.Single(await fixture.ReadAuditRowsAsync("experience.deleted"));
        Assert.Equal(tombstoneBefore.EventId, tombstoneAfter.EventId);
        Assert.Equal(tombstoneBefore.DetailsJson, tombstoneAfter.DetailsJson);
        Assert.Empty(await fixture.ReadAuditRowsAsync("experience.delete_conflict"));
        Assert.NotNull(await fixture.Store.GetAsync(second.ExperienceId, "scope-a",
            CancellationToken.None));
    }

    [Fact]
    public async Task DeletionRollsBackAllPropagationWhenFinalDeleteFails()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        await fixture.InsertEntityAsync("entity-a", "scope-a");
        await fixture.InsertArtifactAsync("artifact-a", "scope-a");
        var experience = await fixture.Store.RecordAsync(Draft("task-1") with
        {
            Decisions = [new DecisionDraft { Summary = "Rollback decision marker." }],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-a",
                    Text = "Rollback follow-up marker.",
                    Priority = "normal"
                }
            ],
            EntityIds = ["entity-a"],
            Artifacts =
            [
                new ExperienceArtifactLinkDraft
                {
                    ArtifactId = "artifact-a",
                    Role = ExperienceArtifactRole.Produced
                }
            ]
        }, CancellationToken.None);
        await fixture.InsertMemoryRowAsync("memory-task", "scope-a", "task_outcome", "task-1",
            "Rollback memory marker.");
        await fixture.InsertEmbeddingAsync("embed-rollback", "experience", experience.ExperienceId);
        await fixture.InsertSearchRowAsync("experience", experience.ExperienceId,
            "Rollback index marker.");
        await fixture.ExecuteAsync("""
            CREATE TRIGGER fail_experience_delete
            BEFORE UPDATE OF status ON TaskExperiences
            WHEN NEW.status = 'deleted'
            BEGIN
                SELECT RAISE(ABORT, 'simulated propagation failure');
            END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() =>
            fixture.Store.DeleteAsync(experience.ExperienceId, "scope-a", "delete-op-fail",
                "user_request", CancellationToken.None));

        var loaded = await fixture.Store.GetAsync(experience.ExperienceId, "scope-a",
            CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Single(loaded.Decisions);
        Assert.Equal(1, await fixture.CountAsync("FollowUps", "experience_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("ExperienceEntities", "experience_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountAsync("ExperienceArtifacts", "experience_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountAllAsync("Artifacts"));
        Assert.Equal("active", (await fixture.ReadMemoryRowAsync("memory-task")).SourceState);
        Assert.Equal(1, await fixture.CountAsync("Embeddings", "owner_id",
            experience.ExperienceId));
        Assert.Equal(1, await fixture.CountSearchRowsAsync("experience", experience.ExperienceId));
        Assert.Empty(await fixture.ReadAuditRowsAsync("experience.deleted"));
    }

    [Fact]
    public async Task SchemaV2ConstraintsAndIndexesSupportExperienceGuarantees()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        var indexSql = await fixture.ScalarListAsync("""
            SELECT sql FROM sqlite_master
            WHERE type='index' AND tbl_name IN ('TaskExperiences','AuditEvents')
              AND sql IS NOT NULL
            ORDER BY name;
            """);

        Assert.Contains(indexSql, sql =>
            sql.Contains("CREATE UNIQUE INDEX UX_TaskExperiences_Task", StringComparison.Ordinal) &&
            sql.Contains("ON TaskExperiences(task_id)", StringComparison.Ordinal));
        Assert.Contains(indexSql, sql =>
            sql.Contains("CREATE INDEX IX_TaskExperiences_ObjectiveHash", StringComparison.Ordinal) &&
            sql.Contains("ON TaskExperiences(objective_hash)", StringComparison.Ordinal) &&
            !sql.Contains("UNIQUE", StringComparison.Ordinal));
        Assert.Contains(indexSql, sql =>
            sql.Contains("CREATE INDEX IX_TaskExperiences_ScopeCreated", StringComparison.Ordinal) &&
            sql.Contains("ON TaskExperiences(scope_id, created_utc)", StringComparison.Ordinal));
        Assert.Contains(indexSql, sql =>
            sql.Contains("CREATE UNIQUE INDEX UX_AuditEvents_EventKey", StringComparison.Ordinal) &&
            sql.Contains("WHERE event_key IS NOT NULL", StringComparison.Ordinal));

        const string objective = "Schema constraint objective.";
        var hash = ExperiencePolicy.Hash(objective);
        _ = await fixture.Store.RecordAsync(Draft("task-1", "scope-a", objective),
            CancellationToken.None);
        var duplicateTask = """
            INSERT INTO TaskExperiences(
                experience_id, task_id, scope_id, objective, objective_hash, created_utc,
                outcome, importance, sensitivity, retention_class, status, source_trust,
                policy_version, content_hash, derived_stale)
            VALUES ('raw-duplicate', 'task-1', 'scope-a', 'Raw', $hash, $now, 'succeeded', 0,
                'normal', 'long', 'active', 'system', 'm1b-v1', $hash, 0);
            """;
        await Assert.ThrowsAsync<SqliteException>(() =>
            fixture.ExecuteAsync(duplicateTask, ("$hash", hash),
                ("$now", ExperiencePolicy.Format(Start))));
        await fixture.ExecuteAsync("""
            INSERT INTO TaskExperiences(
                experience_id, task_id, scope_id, objective, objective_hash, created_utc,
                outcome, importance, sensitivity, retention_class, status, source_trust,
                policy_version, content_hash, derived_stale)
            VALUES ('raw-second', 'task-2', 'scope-a', 'Raw', $hash, $now, 'succeeded', 0,
                'normal', 'long', 'active', 'system', 'm1b-v1', $hash, 0);
            """, ("$hash", hash), ("$now", ExperiencePolicy.Format(Start)));
        Assert.Equal(2, await fixture.CountAllAsync("TaskExperiences"));

        await fixture.ExecuteAsync("""
            INSERT INTO AuditEvents(event_type, details_json, created_utc, event_key)
            VALUES ('raw.event', '{}', $now, 'raw-key');
            """, ("$now", ExperiencePolicy.Format(Start)));
        await Assert.ThrowsAsync<SqliteException>(() => fixture.ExecuteAsync("""
            INSERT INTO AuditEvents(event_type, details_json, created_utc, event_key)
            VALUES ('raw.event', '{}', $now, 'raw-key');
            """, ("$now", ExperiencePolicy.Format(Start))));
    }

    [Fact]
    public async Task RecordValidatesBoundsAndCredentialsBeforePersisting()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");

        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-over") with
            {
                Objective = new string('a', ExperiencePolicy.MaximumObjectiveBytes + 1)
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-credential") with
            {
                ExecutionSummary = "password = \"correct-horse-battery\""
            }, CancellationToken.None));
        await Assert.ThrowsAsync<ExperienceValidationException>(() =>
            fixture.Store.RecordAsync(Draft("task-outcome") with
            {
                Outcome = (ExperienceOutcome)99
            }, CancellationToken.None));
        Assert.Equal(0, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal(0, await fixture.CountAllAsync("AuditEvents"));
    }

    [Fact]
    public async Task CanceledTokenDoesNotPersistAnything()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Store.RecordAsync(Draft("task-canceled"), source.Token));

        Assert.Equal(0, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Equal(0, await fixture.CountAllAsync("AuditEvents"));
    }

    [Fact]
    public async Task ConcurrentCreationAttemptsForSameTaskReturnOneExperience()
    {
        await using var fixture = await ExperienceFixture.CreateAsync();
        await fixture.EnsureScopeAsync("scope-a");

        var firstTask = fixture.Store.RecordAsync(Draft("task-1") with { AttemptId = "attempt-a" },
            CancellationToken.None);
        var secondTask = fixture.Store.RecordAsync(Draft("task-1") with { AttemptId = "attempt-b" },
            CancellationToken.None);
        var results = await Task.WhenAll(firstTask, secondTask);

        Assert.Equal(results[0].ExperienceId, results[1].ExperienceId);
        Assert.Equal(1, await fixture.CountAllAsync("TaskExperiences"));
        Assert.Single(await fixture.ReadAuditRowsAsync("experience.created"));
        Assert.Equal(2, (await fixture.CountAllAsync("AuditEvents")) -
            (await fixture.CountAllAsync("TaskExperiences")));
    }

    private static ExperienceDraft Draft(
        string taskId,
        string scopeId = "scope-a",
        string objective = "Summarize the project status.") => new()
        {
            TaskId = taskId,
            SessionId = "session-1",
            ScopeId = scopeId,
            Objective = objective,
            Outcome = ExperienceOutcome.Succeeded,
            Importance = 60,
            AttemptId = "attempt-1"
        };

    private sealed class MutableClock(DateTimeOffset start) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = start;
    }

    private sealed record AuditRow(
        long EventId,
        string? TaskId,
        string EventType,
        string DetailsJson,
        string? EventKey);

    private sealed record MemoryRow(string SourceState, string Content, string UpdatedUtc);

    private sealed class ExperienceFixture : IAsyncDisposable
    {
        private ExperienceFixture(string databasePath, SqliteDatabase database, MutableClock clock,
            IncrementingIdGenerator ids, SqliteExperienceStore store)
        {
            DatabasePath = databasePath;
            Database = database;
            Clock = clock;
            Ids = ids;
            Store = store;
        }

        public string DatabasePath { get; }

        public SqliteDatabase Database { get; }

        public MutableClock Clock { get; }

        public IncrementingIdGenerator Ids { get; }

        public SqliteExperienceStore Store { get; }

        public static async Task<ExperienceFixture> CreateAsync()
        {
            var directory = Path.Combine(Path.GetTempPath(),
                $"rio-experience-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var clock = new MutableClock(Start);
            var ids = new IncrementingIdGenerator("exp");
            var store = new SqliteExperienceStore(database, clock, ids);
            return new ExperienceFixture(databasePath, database, clock, ids, store);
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

        public Task InsertMemoryRowAsync(string memoryId, string scopeId, string sourceKind,
            string? sourceRef, string content) => ExecuteAsync("""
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

        public Task InsertEmbeddingAsync(string embeddingId, string ownerKind, string ownerId) =>
            ExecuteAsync("""
                INSERT INTO Embeddings(
                    embedding_id, owner_kind, owner_id, model_id, dimension, vector, created_utc)
                VALUES ($id, $kind, $owner, 'test-model', 1, x'00', $now);
                """, ("$id", embeddingId), ("$kind", ownerKind), ("$owner", ownerId),
                ("$now", ExperiencePolicy.Format(Clock.UtcNow)));

        public Task InsertProactiveFollowUpAsync(string followUpId, string scopeId, string text) =>
            ExecuteAsync("""
                INSERT INTO FollowUps(
                    follow_up_id, experience_id, source_kind, source_ref, scope_id, text, due_utc,
                    priority, state, created_utc, updated_utc, decided_by)
                VALUES ($id, NULL, 'user', NULL, $scope, $text, NULL, 'normal', 'open', $now, $now,
                    NULL);
                """, ("$id", followUpId), ("$scope", scopeId), ("$text", text),
                ("$now", ExperiencePolicy.Format(Clock.UtcNow)));

        public async Task InsertSearchRowAsync(string ownerKind, string ownerId, string body)
        {
            if (await TableExistsAsync("SearchIndex"))
            {
                await ExecuteAsync("""
                    INSERT INTO SearchIndex(owner_kind, owner_id, body)
                    VALUES ($kind, $id, $body);
                    """, ("$kind", ownerKind), ("$id", ownerId), ("$body", body));
                return;
            }

            await ExecuteAsync("""
                INSERT OR IGNORE INTO SearchTerms(owner_kind, owner_id, term)
                VALUES ($kind, $id, $term);
                """, ("$kind", ownerKind), ("$id", ownerId), ("$term", body));
        }

        public async Task<long> CountSearchRowsAsync(string ownerKind, string ownerId)
        {
            var table = await TableExistsAsync("SearchIndex") ? "SearchIndex" : "SearchTerms";
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT COUNT(*) FROM {table} WHERE owner_kind=$kind AND owner_id=$id;";
            command.Parameters.AddWithValue("$kind", ownerKind);
            command.Parameters.AddWithValue("$id", ownerId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<bool> TableExistsAsync(string table)
        {
            var found = await ScalarAsync(
                "SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name=$name LIMIT 1;",
                ("$name", table));
            return found is not null;
        }

        public async Task<string?> ScalarAsync(string sql,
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

            var result = await command.ExecuteScalarAsync();
            return result is null or DBNull ? null : Convert.ToString(result);
        }

        public async Task InsertPendingTaskStepAsync(string taskId, string stepId)
        {
            await ExecuteAsync("""
                INSERT OR IGNORE INTO Sessions(session_id, created_utc) VALUES ('session-1', $now);
                """, ("$now", ExperiencePolicy.Format(Clock.UtcNow)));
            await ExecuteAsync("""
                INSERT INTO Tasks(
                    task_id, session_id, client_submission_id, payload_hash, state,
                    created_utc, updated_utc)
                VALUES ($task, 'session-1', $submission, $hash, 'running', $now, $now);
                """, ("$task", taskId), ("$submission", "submission-" + taskId),
                ("$hash", ExperiencePolicy.Hash(taskId)),
                ("$now", ExperiencePolicy.Format(Clock.UtcNow)));
            await ExecuteAsync("""
                INSERT INTO TaskSteps(
                    task_id, step_id, description, dependencies_json, expected_outcome, status)
                VALUES ($task, $step, 'Pending step', '[]', 'Outcome', 'pending');
                """, ("$task", taskId), ("$step", stepId));
        }

        public async Task ExecuteAsync(string sql,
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

            await command.ExecuteNonQueryAsync();
        }

        public async Task<List<string>> ScalarListAsync(string sql)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var results = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(reader.GetString(0));
            }

            return results;
        }

        public async Task<List<AuditRow>> ReadAuditRowsAsync(string eventType)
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
                results.Add(ReadAudit(reader));
            }

            return results;
        }

        public async Task<List<AuditRow>> ReadAllAuditRowsAsync()
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT event_id, task_id, event_type, details_json, event_key
                FROM AuditEvents ORDER BY event_id;
                """;
            var results = new List<AuditRow>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(ReadAudit(reader));
            }

            return results;
        }

        public async Task<MemoryRow> ReadMemoryRowAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT source_state, content, updated_utc FROM MemoryItems WHERE memory_id=$id;
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return new MemoryRow(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }

        public async Task<long> CountAsync(string table, string column, string value)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {column}=$value;";
            command.Parameters.AddWithValue("$value", value);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<long> CountAllAsync(string table)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            return (long)(await command.ExecuteScalarAsync())!;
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
            var directory = Path.GetDirectoryName(DatabasePath)!;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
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

        private static AuditRow ReadAudit(SqliteDataReader reader) => new(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }
}
