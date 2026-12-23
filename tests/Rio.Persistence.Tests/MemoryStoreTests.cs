using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Memory;
using Rio.Persistence;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class MemoryStoreTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AddRequiresAnExplicitExistingScopeAndDoesNotCreateOneImplicitly()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await Assert.ThrowsAsync<MemoryNotFoundException>(() =>
            fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None));
        Assert.Null(await fixture.Store.GetScopeAsync("user-1", CancellationToken.None));
    }

    [Fact]
    public async Task AddPersistsEpistemicClassProvenanceAndEvidenceWithoutContentInAudit()
    {
        const string content = "The user lives in Paris";
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        var item = await fixture.Store.AddAsync(Fact("user-1", content), CancellationToken.None);

        Assert.Equal(EpistemicClass.ConfirmedUserFact, item.EpistemicClass);
        Assert.Equal(MemoryStatus.Active, item.Status);
        Assert.Equal(MemorySourceState.Active, item.SourceState);
        Assert.Equal(MemorySourceTrust.TrustedUser, item.SourceTrust);
        Assert.Equal(MemoryExtractionMethod.UserCreated, item.ExtractionMethod);
        Assert.Equal(Start, item.CreatedUtc);
        Assert.Equal(MemoryPolicy.CurrentPolicyVersion, item.PolicyVersion);
        Assert.Equal(item.ContentHash, item.Version);

        var evidence = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);
        var row = Assert.Single(evidence);
        Assert.Equal(MemorySourceTrust.TrustedUser, row.SourceTrust);
        Assert.True(row.Independent);

        var audit = await fixture.ReadAuditAsync("memory.created");
        var details = Assert.Single(audit);
        Assert.DoesNotContain(content, details, StringComparison.Ordinal);
        Assert.Contains(item.MemoryId, details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModelInferredCandidateIsNeverPromotedAutomatically()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var candidate = await fixture.Store.AddAsync(ModelCandidate("user-1", "Maybe the user lives in Paris"),
            CancellationToken.None);

        Assert.Equal(MemoryStatus.Candidate, candidate.Status);
        Assert.Equal(EpistemicClass.ModelInferredCandidate, candidate.EpistemicClass);

        // Reading never promotes.
        var read = await fixture.Store.GetAsync(candidate.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(EpistemicClass.ModelInferredCandidate, read!.EpistemicClass);
        Assert.Equal(MemoryStatus.Candidate, read.Status);

        // An ordinary correction may not raise confidence beyond the class ceiling...
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.UpdateAsync(
            candidate.MemoryId, "user-1", candidate.Version,
            new MemoryEdit { Content = "The user lives in Paris", Confidence = 100, ReasonCode = "user_fix" },
            CancellationToken.None));

        // ...and may not change the epistemic class without evidence-backed confirmation.
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.UpdateAsync(
            candidate.MemoryId, "user-1", candidate.Version,
            new MemoryEdit
            {
                Content = "The user lives in Paris",
                EpistemicClass = EpistemicClass.ConfirmedUserFact,
                ReasonCode = "user_fix"
            },
            CancellationToken.None));

        var confirmed = await fixture.Store.ConfirmAsync(candidate.MemoryId, "user-1",
            EpistemicClass.ConfirmedUserFact, "owner:explicit-confirmation", CancellationToken.None);

        Assert.Equal(EpistemicClass.ConfirmedUserFact, confirmed.EpistemicClass);
        Assert.Equal(MemoryStatus.Active, confirmed.Status);
        var evidence = await fixture.Store.GetEvidenceAsync(confirmed.MemoryId, "user-1", CancellationToken.None);
        Assert.Contains(evidence, row =>
            row.SourceTrust == MemorySourceTrust.TrustedUser && row.Independent &&
            row.SourceRef == "owner:explicit-confirmation");
        Assert.Contains(await fixture.ReadAuditAsync("memory.promoted"), details =>
            details.Contains("model_inferred_candidate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorrectionCreatesANewVersionAndKeepsThePreviousOneSuperseded()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var original = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);

        var corrected = await fixture.Store.UpdateAsync(original.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "Lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None);

        Assert.NotEqual(original.MemoryId, corrected.MemoryId);
        Assert.Equal(original.MemoryId, corrected.SupersedesMemoryId);
        Assert.Equal("Lives in Lyon", corrected.Content);
        Assert.Equal(EpistemicClass.ConfirmedUserFact, corrected.EpistemicClass);

        var previous = await fixture.Store.GetAsync(original.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(MemoryStatus.Superseded, previous!.Status);

        var links = await fixture.Store.GetLinksAsync(corrected.MemoryId, "user-1", CancellationToken.None);
        Assert.Contains(links, link =>
            link.Kind == MemoryLinkKind.Supersedes && link.FromMemoryId == original.MemoryId &&
            link.ToMemoryId == corrected.MemoryId);

        // The old content-hash token is stale for the new version.
        await Assert.ThrowsAsync<MemoryVersionConflictException>(() => fixture.Store.UpdateAsync(
            corrected.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "Lives in Nice", ReasonCode = "user_correction" },
            CancellationToken.None));

        // A correction that does not alter content is rejected instead of creating a duplicate version.
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.UpdateAsync(
            corrected.MemoryId, "user-1", corrected.Version,
            new MemoryEdit { Content = "Lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None));
    }

    [Fact]
    public async Task CorrectionPreservesASingleEntityAssociationOnTheNewVersion()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var person = await fixture.Store.EnsureEntityAsync("user-1", "Alice", "person", null,
            CancellationToken.None);
        var original = await fixture.Store.AddAsync(
            Fact("user-1", "Lives in Paris") with { EntityIds = [person.EntityId] },
            CancellationToken.None);

        var corrected = await fixture.Store.UpdateAsync(original.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "Lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None);

        Assert.Equal(new[] { person.EntityId }, await fixture.ReadEntityIdsAsync(corrected.MemoryId));
        Assert.Equal(new[] { person.EntityId }, await fixture.ReadEntityIdsAsync(original.MemoryId));
    }

    [Fact]
    public async Task CorrectionAndConfirmationPreserveMultipleEntityAssociations()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var person = await fixture.Store.EnsureEntityAsync("user-1", "Alice", "person", null,
            CancellationToken.None);
        var city = await fixture.Store.EnsureEntityAsync("user-1", "Lyon", "place", ["Lyons"],
            CancellationToken.None);
        var original = await fixture.Store.AddAsync(new MemoryDraft
        {
            ScopeId = "user-1",
            Category = MemoryCategory.Semantic,
            Subject = "user.residence",
            Predicate = "plans_to_move_to",
            Content = "The user plans to move to Lyon",
            Importance = 60,
            Confidence = 70,
            EpistemicClass = EpistemicClass.UserIntention,
            SourceKind = MemorySourceKind.UserExplicit,
            SourceRef = "conversation:5",
            SourceTrust = MemorySourceTrust.TrustedUser,
            ExtractionMethod = MemoryExtractionMethod.UserCreated,
            RetentionClass = RetentionClass.Standard,
            EntityIds = [person.EntityId, city.EntityId]
        }, CancellationToken.None);

        var corrected = await fixture.Store.UpdateAsync(original.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "The user intends to move to Lyon next year", ReasonCode = "user_correction" },
            CancellationToken.None);
        string[] expected = [person.EntityId, city.EntityId];
        expected = [.. expected.Order(StringComparer.Ordinal)];
        Assert.Equal(expected, await fixture.ReadEntityIdsAsync(corrected.MemoryId));

        var confirmed = await fixture.Store.ConfirmAsync(corrected.MemoryId, "user-1",
            EpistemicClass.ConfirmedUserFact, "owner:explicit-confirmation", CancellationToken.None);
        Assert.Equal(EpistemicClass.ConfirmedUserFact, confirmed.EpistemicClass);
        Assert.Equal(expected, await fixture.ReadEntityIdsAsync(confirmed.MemoryId));
        Assert.Equal(expected, await fixture.ReadEntityIdsAsync(original.MemoryId));
    }

    [Fact]
    public async Task FailedCorrectionRollsBackAndPreservesOriginalAssociations()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var person = await fixture.Store.EnsureEntityAsync("user-1", "Alice", "person", null,
            CancellationToken.None);
        var evidence = Enumerable.Range(0, MemoryPolicy.MaximumEvidencePerItem - 1)
            .Select(index => new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = $"user:statement:{index}",
                SourceTrust = MemorySourceTrust.TrustedUser
            })
            .ToArray();
        var original = await fixture.Store.AddAsync(
            Fact("user-1", "Lives in Paris") with { EntityIds = [person.EntityId], Evidence = evidence },
            CancellationToken.None);
        Assert.Equal(MemoryPolicy.MaximumEvidencePerItem,
            (await fixture.Store.GetEvidenceAsync(original.MemoryId, "user-1", CancellationToken.None)).Count);

        // The replacement reaches the per-item evidence ceiling mid-transaction, so the whole
        // correction must roll back.
        await Assert.ThrowsAsync<MemoryConflictException>(() => fixture.Store.UpdateAsync(
            original.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "Lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None));

        var stored = await fixture.Store.GetAsync(original.MemoryId, "user-1", CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(MemoryStatus.Active, stored.Status);
        Assert.Equal("Lives in Paris", stored.Content);
        Assert.Equal(1, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(new[] { person.EntityId }, await fixture.ReadEntityIdsAsync(original.MemoryId));
    }

    [Fact]
    public async Task CredentialLikeEvidenceReferenceIsRejectedOnAddAndNothingIsPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var draft = Fact("user-1", "Lives in Paris") with
        {
            Evidence =
            [
                new MemoryEvidenceDraft
                {
                    SourceKind = MemorySourceKind.UserExplicit,
                    SourceRef = "password=hunter2",
                    SourceTrust = MemorySourceTrust.TrustedUser
                }
            ]
        };

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddAsync(draft, CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEvidence"));
    }

    [Fact]
    public async Task CredentialLikeEvidenceReferenceIsRejectedByAddEvidenceAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);
        var before = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddEvidenceAsync(item.MemoryId, "user-1", new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = "password=hunter2",
                SourceTrust = MemorySourceTrust.TrustedUser
            }, CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        var after = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(before.Count, after.Count);
        Assert.DoesNotContain(after, row =>
            row.SourceRef is not null && row.SourceRef.Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CredentialLikeEvidenceReferenceIsRejectedByConfirmAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var candidate = await fixture.Store.AddAsync(
            ModelCandidate("user-1", "Maybe the user lives in Paris"), CancellationToken.None);
        var before = await fixture.Store.GetEvidenceAsync(candidate.MemoryId, "user-1", CancellationToken.None);

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.ConfirmAsync(
            candidate.MemoryId, "user-1", EpistemicClass.ConfirmedUserFact, "password=hunter2",
            CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        var stored = await fixture.Store.GetAsync(candidate.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(EpistemicClass.ModelInferredCandidate, stored!.EpistemicClass);
        Assert.Equal(MemoryStatus.Candidate, stored.Status);
        var after = await fixture.Store.GetEvidenceAsync(candidate.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(before.Count, after.Count);
    }

    [Fact]
    public async Task CredentialLikeEntityNameOrAliasIsRejectedAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.EnsureEntityAsync(
            "user-1", "sk-abcdefghijklmnopqrstuvwx", "person", null, CancellationToken.None));
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.EnsureEntityAsync(
            "user-1", "Alice", "person", ["password=hunter2"], CancellationToken.None));

        Assert.Equal(0, await fixture.CountAllAsync("MemoryEntities"));
    }

    [Theory]
    [InlineData("not-a-hash")]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("password=hunter2")]
    public async Task InvalidSourceHashIsRejectedAndNotPersisted(string sourceHash)
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddAsync(Fact("user-1", "Lives in Paris") with { SourceHash = sourceHash },
                CancellationToken.None));

        if (sourceHash.Length > 0)
        {
            Assert.DoesNotContain(sourceHash, error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEvidence"));
    }

    [Theory]
    [InlineData("user-fragment")]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    [InlineData("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("password=hunter2")]
    public async Task InvalidEvidenceFragmentHashIsRejectedAndNotPersisted(string fragmentHash)
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);
        var before = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddEvidenceAsync(item.MemoryId, "user-1", new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = "user:evidence-1",
                SourceTrust = MemorySourceTrust.TrustedUser,
                Independent = true,
                FragmentHash = fragmentHash
            }, CancellationToken.None));

        if (fragmentHash.Length > 0)
        {
            Assert.DoesNotContain(fragmentHash, error.Message, StringComparison.Ordinal);
        }

        var after = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(before.Count, after.Count);
    }

    [Fact]
    public async Task InvalidEmbeddedEvidenceFragmentHashIsRejectedOnAddAndNothingIsPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var draft = Fact("user-1", "Lives in Paris") with
        {
            Evidence =
            [
                new MemoryEvidenceDraft
                {
                    SourceKind = MemorySourceKind.UserExplicit,
                    SourceRef = "user:evidence-1",
                    SourceTrust = MemorySourceTrust.TrustedUser,
                    FragmentHash = "user-fragment"
                }
            ]
        };

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddAsync(draft, CancellationToken.None));

        Assert.DoesNotContain("user-fragment", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEvidence"));
    }

    [Fact]
    public async Task CredentialLikeModelReferenceIsRejectedAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var draft = ModelCandidate("user-1", "Maybe the user lives in Paris") with
        {
            ModelRef = "password=hunter2"
        };

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddAsync(draft, CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEvidence"));
    }

    [Fact]
    public async Task CredentialLikeEntityKindIsRejectedAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.EnsureEntityAsync(
            "user-1", "Alice", "password=hunter2", null, CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEntities"));
    }

    [Fact]
    public async Task CredentialLikePolicyVersionIsRejectedAndNotPersisted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        var error = await Assert.ThrowsAsync<MemoryValidationException>(() =>
            fixture.Store.AddAsync(Fact("user-1", "Lives in Paris") with { PolicyVersion = "password=hunter2" },
                CancellationToken.None));

        Assert.DoesNotContain("hunter2", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await fixture.CountAllAsync("MemoryItems"));
        Assert.Equal(0, await fixture.CountAllAsync("MemoryEvidence"));
    }

    [Fact]
    public async Task ValidSha256HashesModelReferenceAndEntityKindAreAccepted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var entity = await fixture.Store.EnsureEntityAsync("user-1", "Alice", "person", ["Al"], CancellationToken.None);
        var sourceHash = MemoryPolicy.Hash("source-fragment");
        var evidenceHash = MemoryPolicy.Hash("evidence-fragment");
        var draft = ModelCandidate("user-1", "Maybe the user lives in Paris") with
        {
            ModelRef = "ollama:qwen3.5:4b",
            SourceHash = sourceHash,
            EntityIds = [entity.EntityId],
            Evidence =
            [
                new MemoryEvidenceDraft
                {
                    SourceKind = MemorySourceKind.UserExplicit,
                    SourceRef = "user:evidence-1",
                    SourceTrust = MemorySourceTrust.TrustedUser,
                    Independent = true,
                    FragmentHash = evidenceHash
                }
            ]
        };

        var item = await fixture.Store.AddAsync(draft, CancellationToken.None);

        Assert.Equal("person", entity.EntityKind);
        Assert.Equal(sourceHash, item.SourceHash);
        Assert.Equal("ollama:qwen3.5:4b", item.ModelRef);
        Assert.Equal(entity.EntityId, Assert.Single(await fixture.ReadEntityIdsAsync(item.MemoryId)));
        var evidence = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);
        Assert.Contains(evidence, row => row.FragmentHash == sourceHash);
        Assert.Contains(evidence, row => row.FragmentHash == evidenceHash && row.SourceRef == "user:evidence-1");
    }

    [Fact]
    public async Task UppercaseHexadecimalHashesAreAccepted()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var sourceHash = MemoryPolicy.Hash("source-fragment").ToUpperInvariant();
        var evidenceHash = MemoryPolicy.Hash("evidence-fragment").ToUpperInvariant();
        var draft = Fact("user-1", "Lives in Paris") with
        {
            SourceHash = sourceHash,
            Evidence =
            [
                new MemoryEvidenceDraft
                {
                    SourceKind = MemorySourceKind.UserExplicit,
                    SourceRef = "user:evidence-1",
                    SourceTrust = MemorySourceTrust.TrustedUser,
                    FragmentHash = evidenceHash
                }
            ]
        };

        var item = await fixture.Store.AddAsync(draft, CancellationToken.None);

        Assert.Equal(sourceHash, item.SourceHash);
        var evidence = await fixture.Store.GetEvidenceAsync(item.MemoryId, "user-1", CancellationToken.None);
        Assert.Contains(evidence, row => row.FragmentHash == evidenceHash);
    }

    [Fact]
    public async Task ConflictingActiveFactsAreSurfacedAndNotSilentlyOverwritten()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var first = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);
        var second = await fixture.Store.AddAsync(Fact("user-1", "Lives in Rome"), CancellationToken.None);

        Assert.NotEqual(first.MemoryId, second.MemoryId);
        Assert.Equal(EpistemicClass.UnknownConflicting, second.EpistemicClass);
        Assert.True(second.Confidence <= 40);

        var storedFirst = await fixture.Store.GetAsync(first.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(EpistemicClass.UnknownConflicting, storedFirst!.EpistemicClass);
        Assert.Equal("Lives in Paris", storedFirst.Content);
        Assert.Equal("Lives in Rome", (await fixture.Store.GetAsync(second.MemoryId, "user-1",
            CancellationToken.None))!.Content);

        var conflicts = await fixture.Store.FindConflictsAsync("user-1", CancellationToken.None);
        var conflict = Assert.Single(conflicts);
        Assert.Equal(MemoryConflictStatus.Open, conflict.Status);
        Assert.Equal("user.location", conflict.Subject);
        Assert.Equal("lives_in", conflict.Predicate);

        await Assert.ThrowsAsync<MemoryConflictException>(() => fixture.Store.ConfirmAsync(
            second.MemoryId, "user-1", EpistemicClass.ConfirmedUserFact, "owner:conflict-confirmation",
            CancellationToken.None));
    }

    [Fact]
    public async Task IntentionsAndExternalClaimsStayDistinctFromConfirmedFacts()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        var intention = await fixture.Store.AddAsync(new MemoryDraft
        {
            ScopeId = "user-1",
            Category = MemoryCategory.Semantic,
            Content = "The user intends to move to Lisbon",
            Importance = 60,
            Confidence = 70,
            EpistemicClass = EpistemicClass.UserIntention,
            SourceKind = MemorySourceKind.UserExplicit,
            SourceRef = "conversation:2",
            SourceTrust = MemorySourceTrust.TrustedUser,
            ExtractionMethod = MemoryExtractionMethod.UserCreated,
            RetentionClass = RetentionClass.Standard
        }, CancellationToken.None);

        var external = await fixture.Store.AddAsync(new MemoryDraft
        {
            ScopeId = "user-1",
            Category = MemoryCategory.Semantic,
            Content = "A web page claims the user lives in Rome",
            Importance = 40,
            Confidence = 50,
            EpistemicClass = EpistemicClass.ExternalClaim,
            SourceKind = MemorySourceKind.Conversation,
            SourceRef = "https://example.invalid/page",
            SourceTrust = MemorySourceTrust.UntrustedExternal,
            ExtractionMethod = MemoryExtractionMethod.Deterministic,
            RetentionClass = RetentionClass.Short
        }, CancellationToken.None);

        Assert.Equal(EpistemicClass.UserIntention, intention.EpistemicClass);
        Assert.Equal(MemoryStatus.Active, intention.Status);
        Assert.Equal(EpistemicClass.ExternalClaim, external.EpistemicClass);
        Assert.Equal(MemoryStatus.Candidate, external.Status);
        Assert.NotEqual(intention.EpistemicClass, external.EpistemicClass);
        Assert.NotEqual(EpistemicClass.ConfirmedUserFact, intention.EpistemicClass);
        Assert.NotEqual(EpistemicClass.ConfirmedUserFact, external.EpistemicClass);
    }

    [Fact]
    public async Task SoftDeletionScrubsContentAndPropagatesToDependentRows()
    {
        const string marker = "deleted-content-marker";
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var original = await fixture.Store.AddAsync(Fact("user-1", marker), CancellationToken.None);
        var corrected = await fixture.Store.UpdateAsync(original.MemoryId, "user-1", original.Version,
            new MemoryEdit { Content = "Lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None);
        await fixture.InsertFakeDerivedRowsAsync(corrected.MemoryId);

        var result = await fixture.Store.DeleteAsync(corrected.MemoryId, "user-1", "delete-op-1",
            MemoryDeletionMode.Soft, "user_request", CancellationToken.None);

        Assert.False(result.AlreadyDeleted);
        Assert.Null(await fixture.Store.GetAsync(corrected.MemoryId, "user-1", CancellationToken.None));

        var row = await fixture.ReadItemRowAsync(corrected.MemoryId);
        Assert.Equal("deleted", row.Status);
        Assert.Equal(string.Empty, row.Content);
        Assert.Null(row.Subject);
        Assert.Null(row.Predicate);
        Assert.Null(row.ObjectJson);

        Assert.Equal(0, await fixture.CountAsync("MemoryEvidence", corrected.MemoryId));
        Assert.Equal(0, await fixture.CountLinksAsync(corrected.MemoryId));
        Assert.Equal(0, await fixture.CountAsync("MemoryItemEntities", corrected.MemoryId));
        Assert.Equal(0, await fixture.CountEmbeddingsAsync(corrected.MemoryId));

        var repeated = await fixture.Store.DeleteAsync(corrected.MemoryId, "user-1", "delete-op-1",
            MemoryDeletionMode.Soft, "user_request", CancellationToken.None);
        Assert.True(repeated.AlreadyDeleted);

        await Assert.ThrowsAsync<MemoryOperationIdConflictException>(() => fixture.Store.DeleteAsync(
            corrected.MemoryId, "user-1", "delete-op-1", MemoryDeletionMode.Hard, "user_request",
            CancellationToken.None));

        var audit = await fixture.ReadAuditAsync("memory.deleted");
        var details = Assert.Single(audit);
        Assert.DoesNotContain(marker, details, StringComparison.Ordinal);
        Assert.DoesNotContain("Lives in Lyon", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HardDeletionRemovesTheRowAndKeepsOnlyAMinimalTombstone()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var item = await fixture.Store.AddAsync(Fact("user-1", "Hard delete marker"), CancellationToken.None);

        var result = await fixture.Store.DeleteAsync(item.MemoryId, "user-1", "hard-op-1",
            MemoryDeletionMode.Hard, "user_request", CancellationToken.None);

        Assert.Equal(item.MemoryId, result.MemoryId);
        Assert.Equal("memory.delete:hard-op-1", result.TombstoneId);
        Assert.Equal(0, await fixture.CountItemsAsync(item.MemoryId));
        Assert.Equal(0, await fixture.CountAsync("MemoryEvidence", item.MemoryId));

        var details = Assert.Single(await fixture.ReadAuditAsync("memory.deleted"));
        Assert.Contains(item.MemoryId, details, StringComparison.Ordinal);
        Assert.DoesNotContain("Hard delete marker", details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportWritesBoundedJsonAndNeverOverwrites()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var fact = await fixture.Store.AddAsync(Fact("user-1", "Export marker fact"), CancellationToken.None);
        _ = await fixture.Store.AddAsync(ModelCandidate("user-1", "Export marker candidate"),
            CancellationToken.None);

        var result = await fixture.Store.ExportAsync(new MemoryExportRequest
        {
            ScopeId = "user-1",
            DestinationName = "memory-export.json",
            Limit = 10
        }, CancellationToken.None);

        Assert.Equal(2, result.ItemCount);
        Assert.False(result.Truncated);
        var path = Path.Combine(fixture.ExportRoot, "memory-export.json");
        Assert.True(File.Exists(path));
        using (var document = JsonDocument.Parse(await File.ReadAllTextAsync(path)))
        {
            var root = document.RootElement;
            Assert.Equal("rio.memory.export", root.GetProperty("format").GetString());
            Assert.Equal("user-1", root.GetProperty("scopeId").GetString());
            var items = root.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, items.Length);
            Assert.Contains(items, item =>
                item.GetProperty("memoryId").GetString() == fact.MemoryId &&
                item.GetProperty("content").GetString() == "Export marker fact");
            Assert.All(items, item => Assert.NotEqual(JsonValueKind.Undefined,
                item.GetProperty("epistemicClass").ValueKind));
        }

        await Assert.ThrowsAsync<MemoryExportExistsException>(() => fixture.Store.ExportAsync(
            new MemoryExportRequest { ScopeId = "user-1", DestinationName = "memory-export.json" },
            CancellationToken.None));

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.ExportAsync(
            new MemoryExportRequest { ScopeId = "user-1", DestinationName = "../escape.json" },
            CancellationToken.None));

        var audit = Assert.Single(await fixture.ReadAuditAsync("memory.exported"));
        Assert.Contains("owner_export_root", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("Export marker fact", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetentionExpiryIsStoredAndAppliedOnReadAndList()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var standard = await fixture.Store.AddAsync(Fact("user-1", "Standard retention"),
            CancellationToken.None);
        Assert.Equal(Start.AddDays(365), standard.ExpiresUtc);

        var permanent = await fixture.Store.AddAsync(Fact("user-1", "Permanent retention") with
        {
            RetentionClass = RetentionClass.Permanent
        }, CancellationToken.None);
        Assert.Null(permanent.ExpiresUtc);

        fixture.Clock.UtcNow = Start.AddDays(366);
        var page = await fixture.Store.ListAsync(new MemoryQuery { ScopeId = "user-1" },
            CancellationToken.None);
        Assert.Contains(page.Items, item => item.MemoryId == standard.MemoryId &&
            item.Status == MemoryStatus.Expired);
        Assert.Contains(page.Items, item => item.MemoryId == permanent.MemoryId &&
            item.Status == MemoryStatus.Active);

        var readExpired = await fixture.Store.GetAsync(standard.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(MemoryStatus.Expired, readExpired!.Status);
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            Fact("user-1", "Ephemeral working memory") with { RetentionClass = RetentionClass.Ephemeral },
            CancellationToken.None));
    }

    [Fact]
    public async Task PromotionRequiresIndependentTrustedEvidenceAndAValidTarget()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var candidate = await fixture.Store.AddAsync(ModelCandidate("user-1", "Maybe lives in Paris"),
            CancellationToken.None);

        var modelEvidence = await fixture.Store.AddEvidenceAsync(candidate.MemoryId, "user-1",
            new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.Conversation,
                SourceRef = "model-output:1",
                SourceTrust = MemorySourceTrust.ModelInferred,
                Independent = true,
                FragmentHash = MemoryPolicy.Hash("model-fragment")
            }, CancellationToken.None);
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.PromoteAsync(
            candidate.MemoryId, "user-1", EpistemicClass.ConfirmedUserFact, modelEvidence.EvidenceId,
            CancellationToken.None));

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.PromoteAsync(
            candidate.MemoryId, "user-1", EpistemicClass.UserIntention, modelEvidence.EvidenceId,
            CancellationToken.None));

        var userEvidence = await fixture.Store.AddEvidenceAsync(candidate.MemoryId, "user-1",
            new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = "owner:confirmation-1",
                SourceTrust = MemorySourceTrust.TrustedUser,
                Independent = true,
                FragmentHash = MemoryPolicy.Hash("user-fragment")
            }, CancellationToken.None);
        var promoted = await fixture.Store.PromoteAsync(candidate.MemoryId, "user-1",
            EpistemicClass.ConfirmedUserFact, userEvidence.EvidenceId, CancellationToken.None);

        Assert.Equal(EpistemicClass.ConfirmedUserFact, promoted.EpistemicClass);
        Assert.Equal(MemoryStatus.Active, promoted.Status);
    }

    [Fact]
    public async Task CorrectionPreservesCandidateClassStatusAndModelProvenance()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var candidate = await fixture.Store.AddAsync(ModelCandidate("user-1", "Maybe lives in Paris"),
            CancellationToken.None);

        var corrected = await fixture.Store.UpdateAsync(candidate.MemoryId, "user-1", candidate.Version,
            new MemoryEdit { Content = "Maybe lives in Lyon", ReasonCode = "user_correction" },
            CancellationToken.None);

        Assert.NotEqual(candidate.MemoryId, corrected.MemoryId);
        Assert.Equal(MemoryStatus.Candidate, corrected.Status);
        Assert.Equal(EpistemicClass.ModelInferredCandidate, corrected.EpistemicClass);
        Assert.Equal(MemorySourceTrust.ModelInferred, corrected.SourceTrust);
        Assert.Equal(MemoryExtractionMethod.ModelAssisted, corrected.ExtractionMethod);
        Assert.Equal("ollama:model", corrected.ModelRef);
    }

    [Fact]
    public async Task VerifiedTaskOutcomeCannotBeCreatedByOwnerConfirmationOrUserEvidence()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var candidate = await fixture.Store.AddAsync(ModelCandidate("user-1", "Maybe a task succeeded"),
            CancellationToken.None);

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.ConfirmAsync(
            candidate.MemoryId, "user-1", EpistemicClass.VerifiedTaskOutcome, "owner:confirmation",
            CancellationToken.None));

        var userEvidence = await fixture.Store.AddEvidenceAsync(candidate.MemoryId, "user-1",
            new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = "owner:confirmation-2",
                SourceTrust = MemorySourceTrust.TrustedUser,
                Independent = true,
                FragmentHash = MemoryPolicy.Hash("user-fragment-2")
            }, CancellationToken.None);
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.PromoteAsync(
            candidate.MemoryId, "user-1", EpistemicClass.VerifiedTaskOutcome, userEvidence.EvidenceId,
            CancellationToken.None));

        var unchanged = await fixture.Store.GetAsync(candidate.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(EpistemicClass.ModelInferredCandidate, unchanged!.EpistemicClass);
        Assert.Equal(MemoryStatus.Candidate, unchanged.Status);
    }

    [Fact]
    public async Task ScopesAreStrictlyIsolated()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.Store.EnsureScopeAsync(MemoryScopeKind.User, "user-1", null, null, CancellationToken.None);
        await fixture.Store.EnsureScopeAsync(MemoryScopeKind.Project, "project-1", null, null,
            CancellationToken.None);
        var inUser = await fixture.Store.AddAsync(Fact("user-1", "User scoped fact"), CancellationToken.None);
        var inProject = await fixture.Store.AddAsync(Fact("project-1", "Project scoped fact"),
            CancellationToken.None);

        var userPage = await fixture.Store.ListAsync(new MemoryQuery { ScopeId = "user-1" },
            CancellationToken.None);
        Assert.Equal(new[] { inUser.MemoryId }, userPage.Items.Select(item => item.MemoryId).ToArray());
        var projectPage = await fixture.Store.ListAsync(new MemoryQuery { ScopeId = "project-1" },
            CancellationToken.None);
        Assert.Equal(new[] { inProject.MemoryId },
            projectPage.Items.Select(item => item.MemoryId).ToArray());

        Assert.Null(await fixture.Store.GetAsync(inUser.MemoryId, "project-1", CancellationToken.None));
        await Assert.ThrowsAsync<MemoryNotFoundException>(() => fixture.Store.UpdateAsync(
            inProject.MemoryId, "user-1", inProject.Version,
            new MemoryEdit { Content = "Cross-scope correction", ReasonCode = "user_correction" },
            CancellationToken.None));
    }

    [Fact]
    public async Task ListPaginatesDeterministicallyAndFiltersByCategoryAndStatus()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var first = await fixture.Store.AddAsync(Fact("user-1", "First fact"), CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(1);
        var second = await fixture.Store.AddAsync(Fact("user-1", "Second fact"), CancellationToken.None);
        fixture.Clock.UtcNow = Start.AddMinutes(2);
        var third = await fixture.Store.AddAsync(ModelCandidate("user-1", "Third candidate"),
            CancellationToken.None);

        var pageOne = await fixture.Store.ListAsync(new MemoryQuery { ScopeId = "user-1", Limit = 2 },
            CancellationToken.None);
        Assert.Equal(new[] { third.MemoryId, second.MemoryId },
            pageOne.Items.Select(item => item.MemoryId).ToArray());
        Assert.NotNull(pageOne.ContinuationToken);

        var pageTwo = await fixture.Store.ListAsync(new MemoryQuery
        {
            ScopeId = "user-1",
            Limit = 2,
            ContinuationToken = pageOne.ContinuationToken
        }, CancellationToken.None);
        Assert.Equal(new[] { first.MemoryId }, pageTwo.Items.Select(item => item.MemoryId).ToArray());
        Assert.Null(pageTwo.ContinuationToken);

        var candidates = await fixture.Store.ListAsync(new MemoryQuery
        {
            ScopeId = "user-1",
            Status = MemoryStatus.Candidate
        }, CancellationToken.None);
        Assert.Equal(new[] { third.MemoryId }, candidates.Items.Select(item => item.MemoryId).ToArray());

        var textFiltered = await fixture.Store.ListAsync(new MemoryQuery
        {
            ScopeId = "user-1",
            Text = "Second"
        }, CancellationToken.None);
        Assert.Equal(new[] { second.MemoryId }, textFiltered.Items.Select(item => item.MemoryId).ToArray());

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.ListAsync(
            new MemoryQuery { ScopeId = "user-1", Limit = 0 }, CancellationToken.None));
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.ListAsync(
            new MemoryQuery { ScopeId = "user-1", ContinuationToken = "not-a-token" },
            CancellationToken.None));
    }

    [Fact]
    public async Task DuplicateAddKeepsOneRowAndAddsOnlyNewIndependentEvidence()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        var first = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);
        var duplicate = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris") with
        {
            SourceRef = "conversation:2"
        }, CancellationToken.None);

        Assert.Equal(first.MemoryId, duplicate.MemoryId);
        var evidence = await fixture.Store.GetEvidenceAsync(first.MemoryId, "user-1", CancellationToken.None);
        Assert.Equal(2, evidence.Count);
        Assert.Equal(1, await fixture.CountItemsAsync(first.MemoryId));
    }

    [Fact]
    public async Task CredentialLikeMemoryIsRejectedBeforePersistence()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();
        const string suspicious = "password = \"correct-horse-battery\"";

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            Fact("user-1", suspicious), CancellationToken.None));
        Assert.Empty((await fixture.Store.ListAsync(new MemoryQuery { ScopeId = "user-1" },
            CancellationToken.None)).Items);

        var item = await fixture.Store.AddAsync(Fact("user-1", "Lives in Paris"), CancellationToken.None);
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.UpdateAsync(
            item.MemoryId, "user-1", item.Version,
            new MemoryEdit { Content = suspicious, ReasonCode = "user_correction" },
            CancellationToken.None));
    }

    [Fact]
    public async Task InvalidEpistemicSourceBindingsAreRejected()
    {
        await using var fixture = await MemoryFixture.CreateAsync();
        await fixture.EnsureScopeAsync();

        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            Fact("user-1", "Model-sourced fact") with { SourceTrust = MemorySourceTrust.ModelInferred },
            CancellationToken.None));
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            ModelCandidate("user-1", "User-sourced candidate") with
            {
                SourceTrust = MemorySourceTrust.TrustedUser
            }, CancellationToken.None));
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            Fact("user-1", "User-sourced outcome") with
            {
                EpistemicClass = EpistemicClass.VerifiedTaskOutcome
            }, CancellationToken.None));
        await Assert.ThrowsAsync<MemoryValidationException>(() => fixture.Store.AddAsync(
            new MemoryDraft
            {
                ScopeId = "user-1",
                Category = MemoryCategory.Semantic,
                Content = "Trusted external claim",
                Importance = 10,
                Confidence = 20,
                EpistemicClass = EpistemicClass.ExternalClaim,
                SourceKind = MemorySourceKind.Conversation,
                SourceTrust = MemorySourceTrust.TrustedUser,
                ExtractionMethod = MemoryExtractionMethod.UserCreated,
                RetentionClass = RetentionClass.Short
            }, CancellationToken.None));
    }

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

    private static MemoryDraft ModelCandidate(string scopeId, string content) => new()
    {
        ScopeId = scopeId,
        Category = MemoryCategory.Semantic,
        Subject = "user.location",
        Predicate = "lives_in",
        Content = content,
        Importance = 40,
        Confidence = 40,
        EpistemicClass = EpistemicClass.ModelInferredCandidate,
        SourceKind = MemorySourceKind.Conversation,
        SourceRef = "conversation:model",
        SourceTrust = MemorySourceTrust.ModelInferred,
        ExtractionMethod = MemoryExtractionMethod.ModelAssisted,
        ModelRef = "ollama:model",
        RetentionClass = RetentionClass.Short
    };

    private sealed class MutableClock(DateTimeOffset start) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = start;
    }

    private sealed record ItemRow(string Content, string? Subject, string? Predicate, string? ObjectJson,
        string Status);

    private sealed class MemoryFixture : IAsyncDisposable
    {
        private MemoryFixture(string databasePath, string exportRoot, SqliteDatabase database,
            MutableClock clock, IncrementingIdGenerator ids, SqliteMemoryStore store)
        {
            DatabasePath = databasePath;
            ExportRoot = exportRoot;
            Database = database;
            Clock = clock;
            Ids = ids;
            Store = store;
        }

        public string DatabasePath { get; }

        public string ExportRoot { get; }

        public SqliteDatabase Database { get; }

        public MutableClock Clock { get; }

        public IncrementingIdGenerator Ids { get; }

        public SqliteMemoryStore Store { get; }

        public static async Task<MemoryFixture> CreateAsync()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"rio-memory-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var exportRoot = Path.Combine(directory, "exports");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var clock = new MutableClock(Start);
            var ids = new IncrementingIdGenerator("mem");
            var store = new SqliteMemoryStore(database, clock, ids,
                new MemoryOptions { Enabled = true, ExportRoot = exportRoot });
            return new MemoryFixture(databasePath, exportRoot, database, clock, ids, store);
        }

        public Task EnsureScopeAsync() =>
            Store.EnsureScopeAsync(MemoryScopeKind.User, "user-1", null, null, CancellationToken.None);

        public async Task<string[]> ReadAuditAsync(string eventType)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT details_json FROM AuditEvents WHERE event_type=$type ORDER BY event_id;";
            command.Parameters.AddWithValue("$type", eventType);
            var results = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(reader.GetString(0));
            }

            return [.. results];
        }

        public async Task<ItemRow> ReadItemRowAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT content, subject, predicate, object_json, status
                FROM MemoryItems WHERE memory_id=$id;
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return new ItemRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4));
        }

        public async Task<long> CountAsync(string table, string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE memory_id=$id;";
            command.Parameters.AddWithValue("$id", memoryId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<long> CountItemsAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM MemoryItems WHERE memory_id=$id;";
            command.Parameters.AddWithValue("$id", memoryId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<string[]> ReadEntityIdsAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT entity_id FROM MemoryItemEntities WHERE memory_id=$id ORDER BY entity_id;
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            var results = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                results.Add(reader.GetString(0));
            }

            return [.. results];
        }

        public async Task<long> CountAllAsync(string table)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {table};";
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<long> CountLinksAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM MemoryLinks WHERE from_memory_id=$id OR to_memory_id=$id;
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task<long> CountEmbeddingsAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM Embeddings WHERE owner_kind='memory' AND owner_id=$id;
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        public async Task InsertFakeDerivedRowsAsync(string memoryId)
        {
            await using var connection = OpenConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Embeddings(
                    embedding_id, owner_kind, owner_id, model_id, dimension, vector, created_utc)
                VALUES ('fake-embedding', 'memory', $id, 'test-model', 1, x'00', $now);
                """;
            command.Parameters.AddWithValue("$id", memoryId);
            command.Parameters.AddWithValue("$now", MemoryPolicy.Format(Clock.UtcNow));
            await command.ExecuteNonQueryAsync();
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
    }
}
