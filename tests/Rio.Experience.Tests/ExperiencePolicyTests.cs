using Rio.Experience;
using Xunit;

namespace Rio.Experience.Tests;

public sealed class ExperiencePolicyTests
{
    private static ExperienceDraft ValidDraft() => new()
    {
        TaskId = "task-1",
        SessionId = "session-1",
        ScopeId = "scope-1",
        Objective = "Summarize the project status.",
        Outcome = ExperienceOutcome.Succeeded,
        Importance = 50,
        AttemptId = "attempt-1"
    };

    [Fact]
    public void WireNamesAreLowerCaseSnakeCaseAndRoundTrip()
    {
        AssertWire(ExperienceOutcome.Succeeded, "succeeded");
        AssertWire(ExperienceOutcome.Failed, "failed");
        AssertWire(ExperienceOutcome.Canceled, "canceled");
        AssertWire(ExperienceOutcome.Interrupted, "interrupted");
        AssertWire(ExperienceOutcome.Partial, "partial");

        AssertWire(ExperienceStatus.Active, "active");
        AssertWire(ExperienceStatus.Archived, "archived");
        AssertWire(ExperienceStatus.Redacted, "redacted");
        AssertWire(ExperienceStatus.Deleted, "deleted");

        AssertWire(ExperienceSensitivity.Normal, "normal");
        AssertWire(ExperienceSensitivity.Personal, "personal");
        AssertWire(ExperienceSensitivity.Sensitive, "sensitive");

        AssertWire(ExperienceRetentionClass.Long, "long");

        AssertWire(ExperienceSourceTrust.TrustedUser, "trusted_user");
        AssertWire(ExperienceSourceTrust.System, "system");
        AssertWire(ExperienceSourceTrust.ModelInferred, "model_inferred");

        AssertWire(ExperienceArtifactRole.Produced, "produced");
        AssertWire(ExperienceArtifactRole.Referenced, "referenced");
        AssertWire(ExperienceArtifactRole.Modified, "modified");

        AssertWire(FollowUpSourceKind.Experience, "experience");
        AssertWire(FollowUpSourceKind.Event, "event");
        AssertWire(FollowUpSourceKind.Obligation, "obligation");
        AssertWire(FollowUpSourceKind.User, "user");

        AssertWire(FollowUpState.Open, "open");
        AssertWire(FollowUpState.Suggested, "suggested");
        AssertWire(FollowUpState.Accepted, "accepted");
        AssertWire(FollowUpState.Dismissed, "dismissed");
        AssertWire(FollowUpState.Completed, "completed");
        AssertWire(FollowUpState.Expired, "expired");
    }

    private static void AssertWire<T>(T value, string wire) where T : struct, Enum
    {
        Assert.Equal(wire, ExperiencePolicy.ToWire(value));
        Assert.True(ExperiencePolicy.TryParseWire<T>(wire, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Fact]
    public void WireParsingIsStrictAboutCaseShapeAndUnknownValues()
    {
        Assert.False(ExperiencePolicy.TryParseWire<ExperienceOutcome>("Succeeded", out _));
        Assert.False(ExperiencePolicy.TryParseWire<ExperienceOutcome>("succeeded ", out _));
        Assert.False(ExperiencePolicy.TryParseWire<FollowUpSourceKind>("followup", out _));
        Assert.False(ExperiencePolicy.TryParseWire<FollowUpState>("not_a_state", out _));
        Assert.False(ExperiencePolicy.TryParseWire<ExperienceStatus>(null, out _));
        Assert.True(ExperiencePolicy.TryParseWire<ExperienceOutcome>("partial", out var parsed));
        Assert.Equal(ExperienceOutcome.Partial, parsed);
    }

    [Fact]
    public void ValidMinimalDraftPassesWithSpecificationDefaults()
    {
        var draft = ValidDraft();

        ExperiencePolicy.ValidateDraft(draft);

        Assert.Equal(ExperienceSensitivity.Normal, draft.Sensitivity);
        Assert.Equal(ExperienceRetentionClass.Long, draft.RetentionClass);
        Assert.Equal(ExperienceSourceTrust.System, draft.SourceTrust);
        Assert.Equal(ExperiencePolicy.CurrentPolicyVersion, draft.PolicyVersion);
        Assert.Null(draft.ObjectiveHash);
    }

    [Fact]
    public void ValidFullDraftPasses()
    {
        var draft = ValidDraft() with
        {
            ObjectiveHash = ExperiencePolicy.Hash("Summarize the project status."),
            StartedUtc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
            CompletedUtc = new DateTimeOffset(2026, 12, 19, 10, 5, 0, TimeSpan.Zero),
            ExecutionSummary = "Completed the required verification steps.",
            OutcomeSummary = "The status summary was produced.",
            DecisionSummary = "Kept the existing storage format.",
            Sensitivity = ExperienceSensitivity.Personal,
            SourceTrust = ExperienceSourceTrust.TrustedUser,
            LastVerifiedUtc = new DateTimeOffset(2026, 12, 19, 10, 4, 0, TimeSpan.Zero),
            DerivedStale = false,
            Decisions =
            [
                new DecisionDraft
                {
                    Summary = "Chose the existing storage format.",
                    Rationale = "It preserves compatibility."
                }
            ],
            FollowUps =
            [
                new FollowUpDraft
                {
                    SourceKind = FollowUpSourceKind.Experience,
                    ScopeId = "scope-1",
                    Text = "Review the generated status summary.",
                    Priority = "normal"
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

        ExperiencePolicy.ValidateDraft(draft);
    }

    [Fact]
    public void EverySupportedOutcomeIsValid()
    {
        foreach (var outcome in Enum.GetValues<ExperienceOutcome>())
        {
            ExperiencePolicy.ValidateOutcome(outcome);
            ExperiencePolicy.ValidateDraft(ValidDraft() with { Outcome = outcome });
        }

        Assert.Equal(
            [
                ExperienceOutcome.Succeeded,
                ExperienceOutcome.Failed,
                ExperienceOutcome.Canceled,
                ExperienceOutcome.Interrupted,
                ExperienceOutcome.Partial
            ],
            Enum.GetValues<ExperienceOutcome>());
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateOutcome((ExperienceOutcome)99));
    }

    [Fact]
    public void InvalidDraftPropertiesAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateDraft(null!));

        var invalidDrafts = new[]
        {
            ValidDraft() with { TaskId = "" },
            ValidDraft() with { TaskId = " " },
            ValidDraft() with { TaskId = new string('t', 129) },
            ValidDraft() with { TaskId = "task\u0001" },
            ValidDraft() with { SessionId = new string('s', 129) },
            ValidDraft() with { SessionId = "session\n" },
            ValidDraft() with { ScopeId = "" },
            ValidDraft() with { Objective = "" },
            ValidDraft() with { Objective = "   " },
            ValidDraft() with { ObjectiveHash = "not-a-hash" },
            ValidDraft() with { Outcome = (ExperienceOutcome)99 },
            ValidDraft() with { ExecutionSummary = "" },
            ValidDraft() with { OutcomeSummary = " " },
            ValidDraft() with { DecisionSummary = "" },
            ValidDraft() with { Importance = -1 },
            ValidDraft() with { Importance = 101 },
            ValidDraft() with { Sensitivity = (ExperienceSensitivity)99 },
            ValidDraft() with { RetentionClass = (ExperienceRetentionClass)99 },
            ValidDraft() with { SourceTrust = (ExperienceSourceTrust)99 },
            ValidDraft() with { PolicyVersion = "" },
            ValidDraft() with { AttemptId = "attempt 1" },
            ValidDraft() with { AttemptId = "" },
            ValidDraft() with
            {
                StartedUtc = new DateTimeOffset(2026, 12, 19, 11, 0, 0, TimeSpan.Zero),
                CompletedUtc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero)
            },
            ValidDraft() with
            {
                EntityIds = [""]
            },
            ValidDraft() with
            {
                Decisions = [new DecisionDraft { Summary = "" }]
            },
            ValidDraft() with
            {
                FollowUps =
                [
                    new FollowUpDraft
                    {
                        SourceKind = FollowUpSourceKind.Experience,
                        ScopeId = "scope-2",
                        Text = "Review the result.",
                        Priority = "normal"
                    }
                ]
            },
            ValidDraft() with
            {
                Artifacts =
                [
                    new ExperienceArtifactLinkDraft
                    {
                        ArtifactId = "",
                        Role = ExperienceArtifactRole.Produced
                    }
                ]
            }
        };

        foreach (var draft in invalidDrafts)
        {
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateDraft(draft));
        }
    }

    [Fact]
    public void ScopeAndIdentityAreRequiredAndBounded()
    {
        foreach (var value in new[]
        {
            null,
            "",
            "   ",
            new string('a', ExperiencePolicy.MaximumIdCharacters + 1),
            "id\u0000",
            "id\n"
        })
        {
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateScopeId(value));
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateTaskId(value));
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateExperienceId(value));
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateEntityId(value));
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateArtifactId(value));
        }

        var maxId = new string('a', ExperiencePolicy.MaximumIdCharacters);
        ExperiencePolicy.ValidateScopeId(maxId);
        ExperiencePolicy.ValidateTaskId(maxId);
        ExperiencePolicy.ValidateExperienceId(maxId);
        ExperiencePolicy.ValidateEntityId(maxId);
        ExperiencePolicy.ValidateArtifactId(maxId);
    }

    [Theory]
    [InlineData("delete-op-1", true)]
    [InlineData("A.b:c_1", true)]
    [InlineData("bad op", false)]
    [InlineData("", false)]
    [InlineData("../escape", false)]
    public void OperationAndAttemptIdsAreRestrictedToOpaqueTokens(string value, bool valid)
    {
        if (valid)
        {
            ExperiencePolicy.ValidateOperationId(value);
            ExperiencePolicy.ValidateAttemptId(value);
        }
        else
        {
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateOperationId(value));
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateAttemptId(value));
        }
    }

    [Theory]
    [InlineData("delete", true)]
    [InlineData("user_request", true)]
    [InlineData("a.b-c", true)]
    [InlineData("", false)]
    [InlineData("Upper", false)]
    [InlineData("has space", false)]
    public void ReasonCodesAreRestrictedToLowercaseTokens(string value, bool valid)
    {
        if (valid)
        {
            ExperiencePolicy.ValidateReasonCode(value);
        }
        else
        {
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateReasonCode(value));
        }
    }

    [Fact]
    public void SummaryLengthsAreBoundedInUtf8Bytes()
    {
        var asciiMax = new string('a', ExperiencePolicy.MaximumSummaryBytes);
        var asciiOver = new string('a', ExperiencePolicy.MaximumSummaryBytes + 1);
        var multibyteMax = new string('\u00E9', ExperiencePolicy.MaximumSummaryBytes / 2);
        var multibyteOver = new string('\u00E9', (ExperiencePolicy.MaximumSummaryBytes / 2) + 1);

        ExperiencePolicy.ValidateDraft(ValidDraft() with
        {
            ExecutionSummary = asciiMax,
            OutcomeSummary = asciiMax,
            DecisionSummary = asciiMax
        });
        ExperiencePolicy.ValidateDraft(ValidDraft() with
        {
            ExecutionSummary = multibyteMax,
            OutcomeSummary = multibyteMax,
            DecisionSummary = multibyteMax
        });

        foreach (var summary in new[] { asciiOver, multibyteOver })
        {
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateDraft(ValidDraft() with { ExecutionSummary = summary }));
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateDraft(ValidDraft() with { OutcomeSummary = summary }));
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateDraft(ValidDraft() with { DecisionSummary = summary }));
        }
    }

    [Fact]
    public void ObjectiveAndChildTextLengthsAreBoundedInUtf8Bytes()
    {
        var objectiveMax = new string('a', ExperiencePolicy.MaximumObjectiveBytes);
        var objectiveOver = new string('a', ExperiencePolicy.MaximumObjectiveBytes + 1);
        ExperiencePolicy.ValidateDraft(ValidDraft() with { Objective = objectiveMax });
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDraft(ValidDraft() with { Objective = objectiveOver }));

        var summaryMax = new string('a', ExperiencePolicy.MaximumSummaryBytes);
        var summaryOver = new string('a', ExperiencePolicy.MaximumSummaryBytes + 1);
        ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft
        {
            Summary = summaryMax,
            Rationale = summaryMax
        });
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft { Summary = summaryOver }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft
            {
                Summary = "Decision.",
                Rationale = summaryOver
            }));

        var followUp = new FollowUpDraft
        {
            SourceKind = FollowUpSourceKind.User,
            ScopeId = "scope-1",
            Text = summaryMax,
            Priority = new string('p', ExperiencePolicy.MaximumPriorityBytes)
        };
        ExperiencePolicy.ValidateFollowUpDraft(followUp);
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpDraft(followUp with { Text = summaryOver }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpDraft(followUp with
            {
                Priority = new string('p', ExperiencePolicy.MaximumPriorityBytes + 1)
            }));
    }

    [Fact]
    public void InvalidUnicodeIsRejectedInEveryTextField()
    {
        var invalid = "bad " + new string((char)0xD800, 1) + " text";

        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDraft(ValidDraft() with { Objective = invalid }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDraft(ValidDraft() with { ExecutionSummary = invalid }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft { Summary = invalid }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft
            {
                Summary = "Decision.",
                Rationale = invalid
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-1",
                Text = invalid,
                Priority = "normal"
            }));
    }

    [Fact]
    public void ReferenceFieldsAreBounded()
    {
        var max = new string('r', ExperiencePolicy.MaximumReferenceBytes);
        var over = new string('r', ExperiencePolicy.MaximumReferenceBytes + 1);

        ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
        {
            SourceKind = FollowUpSourceKind.Event,
            SourceRef = max,
            ScopeId = "scope-1",
            Text = "Follow up on the event.",
            Priority = "normal",
            DecidedBy = max
        });
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Event,
                SourceRef = over,
                ScopeId = "scope-1",
                Text = "Follow up on the event.",
                Priority = "normal"
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Event,
                ScopeId = "scope-1",
                Text = "Follow up on the event.",
                Priority = "normal",
                DecidedBy = over
            }));
    }

    [Theory]
    [InlineData("password = \"correct-horse-battery\"")]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")]
    public void CredentialLikeContentIsRejectedInFreeTextFields(string content)
    {
        var rejects = new Action[]
        {
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with { Objective = content }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with { ExecutionSummary = content }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with { OutcomeSummary = content }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with { DecisionSummary = content }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with
            {
                Decisions = [new DecisionDraft { Summary = content }]
            }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with
            {
                Decisions = [new DecisionDraft { Summary = "Decision.", Rationale = content }]
            }),
            () => ExperiencePolicy.ValidateDraft(ValidDraft() with
            {
                FollowUps =
                [
                    new FollowUpDraft
                    {
                        SourceKind = FollowUpSourceKind.Experience,
                        ScopeId = "scope-1",
                        Text = content,
                        Priority = "normal"
                    }
                ]
            }),
            () => ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                ScopeId = "scope-1",
                Text = "Follow up.",
                Priority = content
            })
        };

        foreach (var reject in rejects)
        {
            var error = Assert.Throws<ExperienceValidationException>(reject);
            Assert.DoesNotContain("correct-horse-battery", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz123456", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DecisionDraftsAreValidated()
    {
        ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft
        {
            Summary = "Chose SQLite.",
            Rationale = "It is the approved embedded store."
        });
        ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft { Summary = "Chose SQLite." });

        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateDecisionDraft(null!));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft { Summary = "" }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft { Summary = " ", Rationale = null }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateDecisionDraft(new DecisionDraft
            {
                Summary = "Chose SQLite.",
                Rationale = " "
            }));
    }

    [Fact]
    public void FollowUpDraftsAreValidated()
    {
        ExperiencePolicy.ValidateFollowUpDraft(new FollowUpDraft
        {
            SourceKind = FollowUpSourceKind.Experience,
            SourceRef = "experience-1",
            ScopeId = "scope-1",
            Text = "Review the result.",
            DueUtc = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero),
            Priority = "normal",
            State = FollowUpState.Suggested,
            DecidedBy = "user-1"
        });

        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateFollowUpDraft(null!));
        var invalid = new[]
        {
            new FollowUpDraft
            {
                SourceKind = (FollowUpSourceKind)99,
                ScopeId = "scope-1",
                Text = "Review.",
                Priority = "normal"
            },
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "",
                Text = "Review.",
                Priority = "normal"
            },
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-1",
                Text = "",
                Priority = "normal"
            },
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-1",
                Text = "Review.",
                Priority = ""
            },
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-1",
                Text = "Review.",
                Priority = "normal",
                State = (FollowUpState)99
            },
            new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.User,
                ScopeId = "scope-1",
                Text = "Review.",
                Priority = "normal",
                SourceRef = " "
            }
        };

        foreach (var draft in invalid)
        {
            Assert.Throws<ExperienceValidationException>(() =>
                ExperiencePolicy.ValidateFollowUpDraft(draft));
        }
    }

    [Fact]
    public void EntityRelationshipInputsAreValidated()
    {
        ExperiencePolicy.ValidateEntityLink(new ExperienceEntityLink
        {
            ExperienceId = "experience-1",
            EntityId = "entity-1"
        });

        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateEntityLink(null!));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateEntityLink(new ExperienceEntityLink
            {
                ExperienceId = "",
                EntityId = "entity-1"
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateEntityLink(new ExperienceEntityLink
            {
                ExperienceId = "experience-1",
                EntityId = " "
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateEntityLink(new ExperienceEntityLink
            {
                ExperienceId = "experience-1",
                EntityId = new string('e', 129)
            }));
    }

    [Fact]
    public void ArtifactRelationshipInputsAreValidated()
    {
        foreach (var role in Enum.GetValues<ExperienceArtifactRole>())
        {
            ExperiencePolicy.ValidateArtifactLink(new ExperienceArtifactLink
            {
                ExperienceId = "experience-1",
                ArtifactId = "artifact-1",
                Role = role
            });
            ExperiencePolicy.ValidateArtifactLinkDraft(new ExperienceArtifactLinkDraft
            {
                ArtifactId = "artifact-1",
                Role = role
            });
        }

        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateArtifactLink(null!));
        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateArtifactLinkDraft(null!));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateArtifactLink(new ExperienceArtifactLink
            {
                ExperienceId = "",
                ArtifactId = "artifact-1",
                Role = ExperienceArtifactRole.Produced
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateArtifactLink(new ExperienceArtifactLink
            {
                ExperienceId = "experience-1",
                ArtifactId = "",
                Role = ExperienceArtifactRole.Produced
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateArtifactLink(new ExperienceArtifactLink
            {
                ExperienceId = "experience-1",
                ArtifactId = "artifact-1",
                Role = (ExperienceArtifactRole)99
            }));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateArtifactLinkDraft(new ExperienceArtifactLinkDraft
            {
                ArtifactId = "artifact-1",
                Role = (ExperienceArtifactRole)99
            }));
    }

    [Fact]
    public void QueriesRequireScopeAndBoundedPagination()
    {
        ExperiencePolicy.ValidateQuery(new ExperienceQuery { ScopeId = "scope-1" });
        ExperiencePolicy.ValidateQuery(new ExperienceQuery
        {
            ScopeId = "scope-1",
            Outcome = ExperienceOutcome.Partial,
            EntityId = "entity-1",
            CreatedFromUtc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
            CreatedToUtc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero),
            Limit = ExperiencePolicy.MaximumListLimit,
            ContinuationToken = "MTA"
        });
        ExperiencePolicy.ValidateQuery(new ExperienceQuery
        {
            ScopeId = "scope-1",
            Limit = 1,
            ContinuationToken = new string('a', ExperiencePolicy.MaximumContinuationTokenCharacters)
        });

        Assert.Throws<ArgumentNullException>(() => ExperiencePolicy.ValidateQuery(null!));
        var invalid = new[]
        {
            new ExperienceQuery { ScopeId = "" },
            new ExperienceQuery { ScopeId = "scope-1", Outcome = (ExperienceOutcome)99 },
            new ExperienceQuery { ScopeId = "scope-1", EntityId = "" },
            new ExperienceQuery
            {
                ScopeId = "scope-1",
                CreatedFromUtc = new DateTimeOffset(2026, 12, 19, 11, 0, 0, TimeSpan.Zero),
                CreatedToUtc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero)
            },
            new ExperienceQuery { ScopeId = "scope-1", Limit = 0 },
            new ExperienceQuery { ScopeId = "scope-1", Limit = ExperiencePolicy.MaximumListLimit + 1 },
            new ExperienceQuery { ScopeId = "scope-1", ContinuationToken = "" },
            new ExperienceQuery { ScopeId = "scope-1", ContinuationToken = "has space" },
            new ExperienceQuery
            {
                ScopeId = "scope-1",
                ContinuationToken = "token+with/slash=="
            },
            new ExperienceQuery
            {
                ScopeId = "scope-1",
                ContinuationToken = new string('a', ExperiencePolicy.MaximumContinuationTokenCharacters + 1)
            }
        };

        foreach (var query in invalid)
        {
            Assert.Throws<ExperienceValidationException>(() => ExperiencePolicy.ValidateQuery(query));
        }
    }

    [Fact]
    public void SimilarExperienceRequestsRequireAHashScopeAndBoundedLimit()
    {
        var hash = ExperiencePolicy.Hash("Objective");
        ExperiencePolicy.ValidateFindSimilar(hash, "scope-1", 1);
        ExperiencePolicy.ValidateFindSimilar(hash, "scope-1", ExperiencePolicy.MaximumListLimit);

        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFindSimilar(null, "scope-1", 50));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFindSimilar("abc", "scope-1", 50));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFindSimilar(hash, "", 50));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFindSimilar(hash, "scope-1", 0));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateFindSimilar(hash, "scope-1", ExperiencePolicy.MaximumListLimit + 1));
    }

    [Fact]
    public void ObjectiveHashIsDeterministicAndHashesMustBeSha256Hex()
    {
        var hash = ExperiencePolicy.Hash("Summarize the project status.");
        Assert.Equal(hash, ExperiencePolicy.Hash("Summarize the project status."));
        Assert.NotEqual(hash, ExperiencePolicy.Hash("Summarize the project status"));
        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);

        ExperiencePolicy.ValidateHash(hash, "objectiveHash");
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateHash(null, "objectiveHash"));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateHash("", "objectiveHash"));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateHash("abc", "objectiveHash"));
        Assert.Throws<ExperienceValidationException>(() =>
            ExperiencePolicy.ValidateHash(new string('g', 64), "objectiveHash"));
    }

    [Fact]
    public void TimestampsRoundTripInRoundtripFormat()
    {
        var timestamp = new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero);
        var formatted = ExperiencePolicy.Format(timestamp);
        Assert.Equal(timestamp, ExperiencePolicy.Parse(formatted));
    }
}
