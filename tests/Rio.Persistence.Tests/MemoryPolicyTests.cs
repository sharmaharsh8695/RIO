using Rio.Memory;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class MemoryPolicyTests
{
    [Fact]
    public void WireNamesAreLowerCaseSnakeCaseAndRoundTrip()
    {
        AssertWire(MemoryScopeKind.User, "user");
        AssertWire(MemoryScopeKind.Project, "project");
        AssertWire(MemoryScopeKind.Task, "task");
        AssertWire(MemoryScopeKind.Session, "session");

        AssertWire(MemoryCategory.Semantic, "semantic");
        AssertWire(MemoryCategory.Episodic, "episodic");
        AssertWire(MemoryCategory.Project, "project");
        AssertWire(MemoryCategory.Procedural, "procedural");

        AssertWire(MemorySensitivity.Normal, "normal");
        AssertWire(MemorySensitivity.Personal, "personal");
        AssertWire(MemorySensitivity.Sensitive, "sensitive");

        AssertWire(EpistemicClass.ConfirmedUserFact, "confirmed_user_fact");
        AssertWire(EpistemicClass.UserIntention, "user_intention");
        AssertWire(EpistemicClass.UserPreference, "user_preference");
        AssertWire(EpistemicClass.VerifiedTaskOutcome, "verified_task_outcome");
        AssertWire(EpistemicClass.ExternalClaim, "external_claim");
        AssertWire(EpistemicClass.ModelInferredCandidate, "model_inferred_candidate");
        AssertWire(EpistemicClass.UnknownConflicting, "unknown_conflicting");

        AssertWire(MemoryStatus.Candidate, "candidate");
        AssertWire(MemoryStatus.Active, "active");
        AssertWire(MemoryStatus.Superseded, "superseded");
        AssertWire(MemoryStatus.Contradicted, "contradicted");
        AssertWire(MemoryStatus.Deleted, "deleted");
        AssertWire(MemoryStatus.Expired, "expired");

        AssertWire(MemorySourceState.Active, "active");
        AssertWire(MemorySourceState.SourceDeleted, "source_deleted");

        AssertWire(RetentionClass.Ephemeral, "ephemeral");
        AssertWire(RetentionClass.Short, "short");
        AssertWire(RetentionClass.Standard, "standard");
        AssertWire(RetentionClass.Long, "long");
        AssertWire(RetentionClass.Permanent, "permanent");

        AssertWire(MemorySourceKind.UserExplicit, "user_explicit");
        AssertWire(MemorySourceKind.TaskOutcome, "task_outcome");
        AssertWire(MemorySourceKind.Conversation, "conversation");
        AssertWire(MemorySourceKind.ProjectFile, "project_file");
        AssertWire(MemorySourceKind.Event, "event");
        AssertWire(MemorySourceKind.Artifact, "artifact");

        AssertWire(MemorySourceTrust.TrustedUser, "trusted_user");
        AssertWire(MemorySourceTrust.System, "system");
        AssertWire(MemorySourceTrust.UntrustedExternal, "untrusted_external");
        AssertWire(MemorySourceTrust.ModelInferred, "model_inferred");

        AssertWire(MemoryExtractionMethod.Deterministic, "deterministic");
        AssertWire(MemoryExtractionMethod.ModelAssisted, "model_assisted");
        AssertWire(MemoryExtractionMethod.UserCreated, "user_created");

        AssertWire(MemoryLinkKind.Related, "related");
        AssertWire(MemoryLinkKind.Supersedes, "supersedes");
        AssertWire(MemoryLinkKind.DerivedFrom, "derived_from");
        AssertWire(MemoryLinkKind.Contradicts, "contradicts");

        AssertWire(MemoryConflictStatus.Open, "open");
        AssertWire(MemoryConflictStatus.Resolved, "resolved");
        AssertWire(MemoryConflictStatus.Unresolvable, "unresolvable");

        AssertWire(MemoryDeletionMode.Soft, "soft");
        AssertWire(MemoryDeletionMode.Hard, "hard");
    }

    private static void AssertWire<T>(T value, string wire) where T : struct, Enum
    {
        Assert.Equal(wire, MemoryPolicy.ToWire(value));
        Assert.True(MemoryPolicy.TryParseWire<T>(wire, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Fact]
    public void WireParsingIsStrictAboutCaseAndShape()
    {
        Assert.False(MemoryPolicy.TryParseWire<EpistemicClass>("ConfirmedUserFact", out _));
        Assert.False(MemoryPolicy.TryParseWire<EpistemicClass>("confirmed-user-fact", out _));
        Assert.False(MemoryPolicy.TryParseWire<EpistemicClass>("confirmed_user_fact ", out _));
        Assert.False(MemoryPolicy.TryParseWire<EpistemicClass>(null, out _));
        Assert.True(MemoryPolicy.TryParseWire<EpistemicClass>("confirmed_user_fact", out var value));
        Assert.Equal(EpistemicClass.ConfirmedUserFact, value);
    }

    [Theory]
    [InlineData(EpistemicClass.ConfirmedUserFact, 100)]
    [InlineData(EpistemicClass.UserPreference, 100)]
    [InlineData(EpistemicClass.VerifiedTaskOutcome, 100)]
    [InlineData(EpistemicClass.UserIntention, 90)]
    [InlineData(EpistemicClass.ExternalClaim, 60)]
    [InlineData(EpistemicClass.ModelInferredCandidate, 50)]
    [InlineData(EpistemicClass.UnknownConflicting, 40)]
    public void ConfidenceCeilingsMatchTheEpistemicClass(EpistemicClass epistemicClass, int ceiling)
    {
        Assert.Equal(ceiling, MemoryPolicy.MaximumConfidence(epistemicClass));
        MemoryPolicy.ValidateConfidenceCeiling(epistemicClass, ceiling);
        Assert.Throws<MemoryValidationException>(() =>
            MemoryPolicy.ValidateConfidenceCeiling(epistemicClass, ceiling + 1));
    }

    [Theory]
    [InlineData(EpistemicClass.ModelInferredCandidate, MemoryStatus.Candidate)]
    [InlineData(EpistemicClass.ExternalClaim, MemoryStatus.Candidate)]
    [InlineData(EpistemicClass.UnknownConflicting, MemoryStatus.Candidate)]
    [InlineData(EpistemicClass.ConfirmedUserFact, MemoryStatus.Active)]
    [InlineData(EpistemicClass.UserIntention, MemoryStatus.Active)]
    [InlineData(EpistemicClass.UserPreference, MemoryStatus.Active)]
    [InlineData(EpistemicClass.VerifiedTaskOutcome, MemoryStatus.Active)]
    public void OnlyEvidenceBackedClassesStartActive(EpistemicClass epistemicClass, MemoryStatus status)
    {
        Assert.Equal(status, MemoryPolicy.DefaultStatus(epistemicClass));
    }

    [Fact]
    public void RetentionMetadataIsComputedDeterministically()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(now.AddDays(30), MemoryPolicy.ComputeExpiry(RetentionClass.Short, now));
        Assert.Equal(now.AddDays(365), MemoryPolicy.ComputeExpiry(RetentionClass.Standard, now));
        Assert.Equal(now.AddYears(5), MemoryPolicy.ComputeExpiry(RetentionClass.Long, now));
        Assert.Null(MemoryPolicy.ComputeExpiry(RetentionClass.Permanent, now));
        Assert.Throws<MemoryValidationException>(() =>
            MemoryPolicy.ComputeExpiry(RetentionClass.Ephemeral, now));
    }

    [Fact]
    public void ContentHashIsDeterministicAndCollisionFreeForConventions()
    {
        Assert.Equal(MemoryPolicy.Hash("Lives in Paris"), MemoryPolicy.Hash("Lives in Paris"));
        Assert.NotEqual(MemoryPolicy.Hash("Lives in Paris"), MemoryPolicy.Hash("Lives in paris"));
        Assert.Equal(64, MemoryPolicy.Hash("anything").Length);
    }

    [Theory]
    [InlineData("password = \"correct-horse-battery\"")]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")]
    public void CredentialLikeContentIsRejected(string content)
    {
        Assert.Throws<MemoryValidationException>(() =>
            MemoryPolicy.EnsureNoCredentialLikeContent(content));
        Assert.Throws<MemoryValidationException>(() => MemoryPolicy.EnsureNoCredentialLikeContent(null, content));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", true)]
    [InlineData("ABCDEF0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789", true)]
    [InlineData("", false)]
    [InlineData("abc", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0", false)]
    [InlineData("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", false)]
    public void HashesMustBeSha256HexDigests(string? hash, bool valid)
    {
        if (valid)
        {
            MemoryPolicy.ValidateHash(hash, "hash");
        }
        else
        {
            var error = Assert.Throws<MemoryValidationException>(() =>
                MemoryPolicy.ValidateHash(hash, "hash"));
            if (!string.IsNullOrEmpty(hash))
            {
                Assert.DoesNotContain(hash, error.Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("export.json")]
    [InlineData("scope-1.export.json")]
    [InlineData("a_b-c.1.json")]
    public void ExportNamesAreRestrictedToJsonFileNames(string name) =>
        MemoryPolicy.ValidateExportName(name);

    [Theory]
    [InlineData("")]
    [InlineData("../export.json")]
    [InlineData("sub/export.json")]
    [InlineData("..\\export.json")]
    [InlineData("export.txt")]
    [InlineData("export.json.exe")]
    public void UnsafeExportNamesAreRejected(string name) =>
        Assert.Throws<MemoryValidationException>(() => MemoryPolicy.ValidateExportName(name));

    [Theory]
    [InlineData("delete-op-1", true)]
    [InlineData("A.b:c_1", true)]
    [InlineData("bad op", false)]
    [InlineData("", false)]
    [InlineData("../escape", false)]
    public void OperationIdsAreRestrictedToOpaqueTokens(string operationId, bool valid)
    {
        if (valid)
        {
            MemoryPolicy.ValidateOperationId(operationId);
        }
        else
        {
            Assert.Throws<MemoryValidationException>(() => MemoryPolicy.ValidateOperationId(operationId));
        }
    }

    [Fact]
    public void SensitivityRequiresTrustedUserProvenance()
    {
        MemoryPolicy.ValidateSensitivity(MemorySensitivity.Personal, MemorySourceTrust.TrustedUser);
        MemoryPolicy.ValidateSensitivity(MemorySensitivity.Sensitive, MemorySourceTrust.TrustedUser);
        Assert.Throws<MemoryValidationException>(() =>
            MemoryPolicy.ValidateSensitivity(MemorySensitivity.Personal, MemorySourceTrust.System));
        Assert.Throws<MemoryValidationException>(() =>
            MemoryPolicy.ValidateSensitivity(MemorySensitivity.Sensitive, MemorySourceTrust.UntrustedExternal));
    }

    [Fact]
    public void OnlyConfirmedClassesArePromotionTargets()
    {
        Assert.True(MemoryPolicy.IsPromotionTarget(EpistemicClass.ConfirmedUserFact));
        Assert.True(MemoryPolicy.IsPromotionTarget(EpistemicClass.UserPreference));
        Assert.True(MemoryPolicy.IsPromotionTarget(EpistemicClass.VerifiedTaskOutcome));
        Assert.False(MemoryPolicy.IsPromotionTarget(EpistemicClass.UserIntention));
        Assert.False(MemoryPolicy.IsPromotionTarget(EpistemicClass.ExternalClaim));
        Assert.False(MemoryPolicy.IsPromotionTarget(EpistemicClass.ModelInferredCandidate));
        Assert.False(MemoryPolicy.IsPromotionTarget(EpistemicClass.UnknownConflicting));
    }
}
