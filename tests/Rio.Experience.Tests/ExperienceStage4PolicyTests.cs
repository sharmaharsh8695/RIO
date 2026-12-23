using Rio.Experience;
using Xunit;

namespace Rio.Experience.Tests;

public sealed class ExperienceStage4PolicyTests
{
    private static FollowUp FollowUp(
        FollowUpState state = FollowUpState.Open,
        string? experienceId = "experience-1",
        string? sourceRef = "source-1",
        string? decidedBy = null,
        DateTimeOffset? dueUtc = null) => new()
    {
        FollowUpId = "follow-up-1",
        ExperienceId = experienceId,
        SourceKind = FollowUpSourceKind.Experience,
        SourceRef = sourceRef,
        ScopeId = "scope-1",
        Text = "Review the result.",
        DueUtc = dueUtc,
        Priority = "normal",
        State = state,
        CreatedUtc = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        UpdatedUtc = new DateTimeOffset(2026, 12, 1, 9, 5, 0, TimeSpan.Zero),
        DecidedBy = decidedBy
    };

    [Theory]
    [InlineData(FollowUpState.Open, FollowUpState.Open, true)]
    [InlineData(FollowUpState.Open, FollowUpState.Accepted, true)]
    [InlineData(FollowUpState.Open, FollowUpState.Dismissed, true)]
    [InlineData(FollowUpState.Open, FollowUpState.Completed, true)]
    [InlineData(FollowUpState.Open, FollowUpState.Suggested, false)]
    [InlineData(FollowUpState.Open, FollowUpState.Expired, false)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Suggested, true)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Accepted, true)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Dismissed, true)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Completed, false)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Open, false)]
    [InlineData(FollowUpState.Suggested, FollowUpState.Expired, false)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Accepted, true)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Completed, true)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Dismissed, true)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Open, false)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Suggested, false)]
    [InlineData(FollowUpState.Accepted, FollowUpState.Expired, false)]
    [InlineData(FollowUpState.Dismissed, FollowUpState.Dismissed, false)]
    [InlineData(FollowUpState.Dismissed, FollowUpState.Open, false)]
    [InlineData(FollowUpState.Dismissed, FollowUpState.Accepted, false)]
    [InlineData(FollowUpState.Completed, FollowUpState.Completed, false)]
    [InlineData(FollowUpState.Completed, FollowUpState.Open, false)]
    [InlineData(FollowUpState.Completed, FollowUpState.Accepted, false)]
    [InlineData(FollowUpState.Expired, FollowUpState.Expired, false)]
    [InlineData(FollowUpState.Expired, FollowUpState.Open, false)]
    public void FollowUpTransitionMatrixMatchesApprovedContract(
        FollowUpState current,
        FollowUpState next,
        bool allowed)
    {
        Assert.Equal(allowed, ExperiencePolicy.IsAllowedFollowUpTransition(current, next));
    }

    [Fact]
    public void ExpiredIsNeverClientSettableOrReachable()
    {
        foreach (var current in Enum.GetValues<FollowUpState>())
        {
            Assert.False(ExperiencePolicy.IsAllowedFollowUpTransition(current, FollowUpState.Expired));
        }
    }

    [Fact]
    public void FollowUpVersionIsDeterministicOpaqueAndDistinguishesNullFromEmpty()
    {
        var baseline = FollowUp();
        var version = ExperiencePolicy.ComputeFollowUpVersion(baseline);
        Assert.Matches("^[0-9a-f]{64}$", version);
        Assert.Equal(version, ExperiencePolicy.ComputeFollowUpVersion(FollowUp()));
        Assert.Equal(version, ExperiencePolicy.ComputeFollowUpVersion(
            FollowUp(dueUtc: null, decidedBy: null, experienceId: "experience-1",
                sourceRef: "source-1")));

        Assert.NotEqual(version, ExperiencePolicy.ComputeFollowUpVersion(
            FollowUp() with { Text = "Review the result different." }));
        Assert.NotEqual(version, ExperiencePolicy.ComputeFollowUpVersion(
            FollowUp() with { Priority = "high" }));
        Assert.NotEqual(version, ExperiencePolicy.ComputeFollowUpVersion(
            FollowUp() with { State = FollowUpState.Accepted }));
        Assert.NotEqual(version, ExperiencePolicy.ComputeFollowUpVersion(
            FollowUp() with { SourceRef = null }));
        Assert.NotEqual(ExperiencePolicy.ComputeFollowUpVersion(FollowUp(sourceRef: null)),
            ExperiencePolicy.ComputeFollowUpVersion(FollowUp(sourceRef: "")));
        Assert.NotEqual(ExperiencePolicy.ComputeFollowUpVersion(FollowUp(decidedBy: null)),
            ExperiencePolicy.ComputeFollowUpVersion(FollowUp(decidedBy: "-")));
        Assert.NotEqual(ExperiencePolicy.ComputeFollowUpVersion(FollowUp(dueUtc: null)),
            ExperiencePolicy.ComputeFollowUpVersion(
                FollowUp(dueUtc: new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero))));

        // The same instant written in another offset is the same canonical UTC value.
        var utc = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        var offset = utc.ToOffset(TimeSpan.FromHours(2));
        Assert.Equal(
            ExperiencePolicy.ComputeFollowUpVersion(FollowUp(dueUtc: utc)),
            ExperiencePolicy.ComputeFollowUpVersion(FollowUp(dueUtc: offset)));
    }

    [Theory]
    [InlineData("execution")]
    [InlineData("outcome")]
    [InlineData("decision")]
    public void CorrectionAndFollowUpUpdateValidateBoundsAndCredentials(string field)
    {
        var hash = ExperiencePolicy.Hash("content");
        ExperiencePolicy.ValidateCorrection(
            "scope-1", "experience-1", "correct-1", hash, "user_correction",
            "Execution summary.", "Outcome summary.", "Decision summary.");
        ExperiencePolicy.ValidateCorrection(
            "scope-1", "experience-1", "correct-1", hash, "user_correction", null, null, null);
        ExperiencePolicy.ValidateFollowUpUpdate(
            "scope-1", "follow-up-1", "update-1", hash, "user_correction",
            "Review the result.", "normal", FollowUpState.Accepted);

        var oversized = new string('a', ExperiencePolicy.MaximumSummaryBytes + 1);
        var credential = "password = \"correct-horse-battery\"";
        switch (field)
        {
            case "execution":
                Assert.Throws<ExperienceValidationException>(() =>
                    ExperiencePolicy.ValidateCorrection("scope-1", "experience-1",
                        "correct-1", hash, "user_correction", oversized, null, null));
                Assert.Throws<ExperienceCredentialLikeException>(() =>
                    ExperiencePolicy.ValidateCorrection("scope-1", "experience-1",
                        "correct-1", hash, "user_correction", credential, null, null));
                break;
            case "outcome":
                Assert.Throws<ExperienceValidationException>(() =>
                    ExperiencePolicy.ValidateCorrection("scope-1", "experience-1",
                        "correct-1", hash, "user_correction", null, " ", null));
                Assert.Throws<ExperienceCredentialLikeException>(() =>
                    ExperiencePolicy.ValidateCorrection("scope-1", "experience-1",
                        "correct-1", hash, "user_correction", null, credential, null));
                break;
            default:
                Assert.Throws<ExperienceValidationException>(() =>
                    ExperiencePolicy.ValidateFollowUpUpdate("scope-1", "follow-up-1",
                        "update-1", hash, "user_correction", " ", "normal", FollowUpState.Open));
                Assert.Throws<ExperienceCredentialLikeException>(() =>
                    ExperiencePolicy.ValidateFollowUpUpdate("scope-1", "follow-up-1",
                        "update-1", hash, "user_correction", credential, "normal",
                        FollowUpState.Open));
                break;
        }
    }

    [Fact]
    public void CorrectionAndFollowUpInputsRejectMalformedHashesAndTokens()
    {
        var validHash = ExperiencePolicy.Hash("content");
        foreach (var badHash in new[] { null, "", "ABC", validHash.ToUpperInvariant(), new string('a', 63) })
        {
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateCorrection("scope-1", "experience-1", "correct-1",
                    badHash, "user_correction", "Summary.", null, null));
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateFollowUpUpdate("scope-1", "follow-up-1", "update-1",
                    badHash, "user_correction", "Review.", "normal", FollowUpState.Open));
        }

        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpId(" "));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateExperienceGet("scope-1", "experience-1", 0, null));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateExperienceGet("scope-1", "experience-1",
                ExperiencePolicy.MaximumListLimit + 1, null));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpQuery(new FollowUpQuery
            {
                ScopeId = "scope-1",
                Limit = 0
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpQuery(new FollowUpQuery
            {
                ScopeId = "scope-1",
                ContinuationToken = "bad token!"
            }));
    }
}
