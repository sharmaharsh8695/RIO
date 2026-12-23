using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Rio.Core;

namespace Rio.Experience;

/// <summary>
/// Deterministic M1b experience policy: bounds, strict UTF-8 validation, credential screening,
/// scope and identity checks, and wire-name conversion. The policy validates caller-supplied input
/// only; it never creates an experience, authorizes an action or derives lifecycle outcomes from
/// model output.
/// </summary>
public static partial class ExperiencePolicy
{
    public const string CurrentPolicyVersion = "m1b-v1";

    /// <summary>Matches the maximum task input text accepted by the runtime and IPC.</summary>
    public const int MaximumObjectiveBytes = 16_384;

    /// <summary>Bounded summary limit proposed by specification section 15.4.</summary>
    public const int MaximumSummaryBytes = 4_096;

    public const int MaximumReferenceBytes = 512;

    public const int MaximumPriorityBytes = 64;

    public const int MaximumIdCharacters = 128;

    public const int DefaultListLimit = 50;

    public const int MaximumListLimit = 200;

    public const int MaximumContinuationTokenCharacters = 512;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex(@"(?<=[a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex PascalBoundary();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationIdPattern();

    [GeneratedRegex("^[a-z][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,512}$", RegexOptions.CultureInvariant)]
    private static partial Regex ContinuationTokenPattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexPattern();

    public static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(StrictUtf8.GetBytes(value)));

    public static string ToWire<T>(T value) where T : struct, Enum
    {
        var name = Enum.GetName(value) ?? throw new ArgumentOutOfRangeException(nameof(value));
        return PascalBoundary().Replace(name, "_$1").ToLowerInvariant();
    }

    public static bool TryParseWire<T>(string? text, out T value) where T : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64)
        {
            return false;
        }

        var normalized = text.Replace("_", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse(normalized, ignoreCase: true, out value) && Enum.IsDefined(value) &&
            string.Equals(ToWire(value), text, StringComparison.Ordinal);
    }

    public static void ValidateDraft(ExperienceDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateTaskId(draft.TaskId);
        if (draft.SessionId is not null)
        {
            ValidateId(draft.SessionId, nameof(draft.SessionId));
        }

        ValidateScopeId(draft.ScopeId);
        ValidateText(draft.Objective, nameof(draft.Objective), MaximumObjectiveBytes);
        if (draft.ObjectiveHash is not null)
        {
            ValidateHash(draft.ObjectiveHash, nameof(draft.ObjectiveHash));
        }

        ValidateOutcome(draft.Outcome);
        ValidateOptionalText(draft.ExecutionSummary, nameof(draft.ExecutionSummary), MaximumSummaryBytes);
        ValidateOptionalText(draft.OutcomeSummary, nameof(draft.OutcomeSummary), MaximumSummaryBytes);
        ValidateOptionalText(draft.DecisionSummary, nameof(draft.DecisionSummary), MaximumSummaryBytes);
        ValidateScore(draft.Importance, nameof(draft.Importance));
        ValidateDefined(draft.Sensitivity, nameof(draft.Sensitivity));
        ValidateDefined(draft.RetentionClass, nameof(draft.RetentionClass));
        ValidateDefined(draft.SourceTrust, nameof(draft.SourceTrust));
        ValidatePolicyVersion(draft.PolicyVersion);
        ValidateTimeline(draft.StartedUtc, draft.CompletedUtc);
        ValidateAttemptId(draft.AttemptId);

        foreach (var decision in draft.Decisions ?? [])
        {
            ValidateDecisionDraft(decision);
        }

        foreach (var followUp in draft.FollowUps ?? [])
        {
            ValidateFollowUpDraft(followUp);
            if (!string.Equals(followUp.ScopeId, draft.ScopeId, StringComparison.Ordinal))
            {
                throw new ExperienceValidationException(
                    "An experience-owned follow-up must use the experience scope.");
            }
        }

        foreach (var entityId in draft.EntityIds ?? [])
        {
            ValidateEntityId(entityId);
        }

        foreach (var artifact in draft.Artifacts ?? [])
        {
            ValidateArtifactLinkDraft(artifact);
        }

        EnsureNoCredentialLikeContent(
            draft.Objective,
            draft.ExecutionSummary,
            draft.OutcomeSummary,
            draft.DecisionSummary,
            draft.ObjectiveHash,
            draft.SessionId,
            draft.PolicyVersion);
    }

    public static void ValidateDecisionDraft(DecisionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateText(draft.Summary, nameof(draft.Summary), MaximumSummaryBytes);
        ValidateOptionalText(draft.Rationale, nameof(draft.Rationale), MaximumSummaryBytes);
        EnsureNoCredentialLikeContent(draft.Summary, draft.Rationale);
    }

    public static void ValidateFollowUpDraft(FollowUpDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateDefined(draft.SourceKind, nameof(draft.SourceKind));
        ValidateReference(draft.SourceRef, nameof(draft.SourceRef));
        ValidateScopeId(draft.ScopeId);
        ValidateText(draft.Text, nameof(draft.Text), MaximumSummaryBytes);
        ValidateText(draft.Priority, nameof(draft.Priority), MaximumPriorityBytes);
        ValidateDefined(draft.State, nameof(draft.State));
        ValidateReference(draft.DecidedBy, nameof(draft.DecidedBy));
        EnsureNoCredentialLikeContent(
            draft.Text,
            draft.Priority,
            draft.SourceRef,
            draft.DecidedBy);
    }

    public static void ValidateEntityLink(ExperienceEntityLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        ValidateExperienceId(link.ExperienceId);
        ValidateEntityId(link.EntityId);
    }

    public static void ValidateArtifactLink(ExperienceArtifactLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        ValidateExperienceId(link.ExperienceId);
        ValidateArtifactId(link.ArtifactId);
        ValidateDefined(link.Role, nameof(link.Role));
    }

    public static void ValidateArtifactLinkDraft(ExperienceArtifactLinkDraft link)
    {
        ArgumentNullException.ThrowIfNull(link);
        ValidateArtifactId(link.ArtifactId);
        ValidateDefined(link.Role, nameof(link.Role));
    }

    public static void ValidateQuery(ExperienceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateScopeId(query.ScopeId);
        if (query.Outcome is { } outcome)
        {
            ValidateOutcome(outcome);
        }

        if (query.EntityId is not null)
        {
            ValidateEntityId(query.EntityId);
        }

        if (query.CreatedFromUtc is { } from && query.CreatedToUtc is { } to && to < from)
        {
            throw new ExperienceValidationException(
                "CreatedToUtc must not be before CreatedFromUtc.");
        }

        ValidateLimit(query.Limit, MaximumListLimit);
        ValidateContinuationToken(query.ContinuationToken);
    }

    public static void ValidateFindSimilar(string? objectiveHash, string? scopeId, int limit)
    {
        ValidateHash(objectiveHash, nameof(objectiveHash));
        ValidateScopeId(scopeId);
        ValidateLimit(limit, MaximumListLimit);
    }

    public static void ValidateExperienceGet(
        string? scopeId,
        string? experienceId,
        int limit,
        string? continuationToken)
    {
        ValidateScopeId(scopeId);
        ValidateExperienceId(experienceId);
        ValidateLimit(limit, MaximumListLimit);
        ValidateContinuationToken(continuationToken);
    }

    public static void ValidateFollowUpQuery(FollowUpQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateScopeId(query.ScopeId);
        if (query.ExperienceId is not null)
        {
            ValidateExperienceId(query.ExperienceId);
        }

        if (query.State is { } state)
        {
            ValidateDefined(state, nameof(query.State));
        }

        if (query.SourceKind is { } sourceKind)
        {
            ValidateDefined(sourceKind, nameof(query.SourceKind));
        }

        ValidateLimit(query.Limit, MaximumListLimit);
        ValidateContinuationToken(query.ContinuationToken);
    }

    public static void ValidateCorrection(
        string? scopeId,
        string? experienceId,
        string? operationId,
        string? expectedContentHash,
        string? reasonCode,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary)
    {
        ValidateScopeId(scopeId);
        ValidateExperienceId(experienceId);
        ValidateOperationId(operationId);
        ValidateLowercaseHash(expectedContentHash, nameof(expectedContentHash));
        ValidateReasonCode(reasonCode);
        ValidateOptionalText(executionSummary, nameof(executionSummary), MaximumSummaryBytes);
        ValidateOptionalText(outcomeSummary, nameof(outcomeSummary), MaximumSummaryBytes);
        ValidateOptionalText(decisionSummary, nameof(decisionSummary), MaximumSummaryBytes);
        EnsureNoCredentialLikeContentForIpc(executionSummary, outcomeSummary, decisionSummary);
    }

    public static void ValidateFollowUpUpdate(
        string? scopeId,
        string? followUpId,
        string? operationId,
        string? expectedVersion,
        string? reasonCode,
        string? text,
        string? priority,
        FollowUpState state)
    {
        ValidateScopeId(scopeId);
        ValidateFollowUpId(followUpId);
        ValidateOperationId(operationId);
        ValidateLowercaseHash(expectedVersion, nameof(expectedVersion));
        ValidateReasonCode(reasonCode);
        ValidateText(text, nameof(text), MaximumSummaryBytes);
        ValidateText(priority, nameof(priority), MaximumPriorityBytes);
        ValidateDefined(state, nameof(state));
        EnsureNoCredentialLikeContentForIpc(text, priority);
    }

    public static void ValidateFollowUpId(string? followUpId) =>
        ValidateId(followUpId, "followUpId");

    public static void ValidateLowercaseHash(string? value, string name)
    {
        if (value is null || value.Length != 64 ||
            value.Any(character => character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))))
        {
            throw new ExperienceValidationException(
                $"{name} must be a 64-character lowercase hexadecimal SHA-256 digest.");
        }
    }

    public static bool IsAllowedFollowUpTransition(FollowUpState current, FollowUpState next)
    {
        if (!Enum.IsDefined(current) || !Enum.IsDefined(next))
        {
            return false;
        }

        if (next == FollowUpState.Expired)
        {
            return false;
        }

        if (current == next)
        {
            return current is FollowUpState.Open or FollowUpState.Suggested or FollowUpState.Accepted;
        }

        return current switch
        {
            FollowUpState.Open => next is FollowUpState.Accepted or FollowUpState.Dismissed or FollowUpState.Completed,
            FollowUpState.Suggested => next is FollowUpState.Accepted or FollowUpState.Dismissed,
            FollowUpState.Accepted => next is FollowUpState.Completed or FollowUpState.Dismissed,
            _ => false
        };
    }

    public static string ComputeFollowUpVersion(FollowUp followUp)
    {
        ArgumentNullException.ThrowIfNull(followUp);
        var builder = new StringBuilder("followup-version-v1;");
        AppendVersionPart(builder, followUp.FollowUpId);
        AppendVersionPart(builder, followUp.ExperienceId);
        AppendVersionPart(builder, ToWire(followUp.SourceKind));
        AppendVersionPart(builder, followUp.SourceRef);
        AppendVersionPart(builder, followUp.ScopeId);
        AppendVersionPart(builder, followUp.Text);
        AppendVersionPart(builder, followUp.DueUtc is { } due ? Format(due) : null);
        AppendVersionPart(builder, followUp.Priority);
        AppendVersionPart(builder, ToWire(followUp.State));
        AppendVersionPart(builder, Format(followUp.CreatedUtc));
        AppendVersionPart(builder, Format(followUp.UpdatedUtc));
        AppendVersionPart(builder, followUp.DecidedBy);
        return Hash(builder.ToString());
    }

    public static void EnsureNoCredentialLikeContentForIpc(params string?[] fragments)
    {
        foreach (var fragment in fragments)
        {
            if (fragment is not null && CredentialInputDetector.ContainsCredentialLikeContent(fragment))
            {
                throw new ExperienceCredentialLikeException(
                    "Experience content was rejected because it appears to contain credential-like content.");
            }
        }
    }

    private static void AppendVersionPart(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-:");
            return;
        }

        builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
    }

    public static void ValidateOutcome(ExperienceOutcome outcome) =>
        ValidateDefined(outcome, nameof(outcome));

    public static void ValidateExperienceId(string? experienceId) =>
        ValidateId(experienceId, "experienceId");

    public static void ValidateTaskId(string? taskId) =>
        ValidateId(taskId, "taskId");

    public static void ValidateScopeId(string? scopeId) =>
        ValidateId(scopeId, "scopeId");

    public static void ValidateEntityId(string? entityId) =>
        ValidateId(entityId, "entityId");

    public static void ValidateArtifactId(string? artifactId) =>
        ValidateId(artifactId, "artifactId");

    public static void ValidateOperationId(string? operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) || !OperationIdPattern().IsMatch(operationId))
        {
            throw new ExperienceValidationException("operationId is invalid.");
        }
    }

    public static void ValidateAttemptId(string? attemptId)
    {
        if (string.IsNullOrWhiteSpace(attemptId) || !OperationIdPattern().IsMatch(attemptId))
        {
            throw new ExperienceValidationException("attemptId is invalid.");
        }
    }

    public static void ValidateReasonCode(string? reasonCode)
    {
        if (string.IsNullOrWhiteSpace(reasonCode) || !ReasonCodePattern().IsMatch(reasonCode))
        {
            throw new ExperienceValidationException("reasonCode is invalid.");
        }
    }

    public static void ValidateHash(string? value, string name)
    {
        if (string.IsNullOrEmpty(value) || !Sha256HexPattern().IsMatch(value))
        {
            throw new ExperienceValidationException(
                $"{name} must be a 64-character hexadecimal SHA-256 digest.");
        }
    }

    public static void ValidateLimit(int limit, int maximum)
    {
        if (limit < 1 || limit > maximum)
        {
            throw new ExperienceValidationException("limit is outside the allowed range.");
        }
    }

    public static void ValidateReference(string? value, string name)
    {
        if (value is not null)
        {
            ValidateText(value, name, MaximumReferenceBytes);
        }
    }

    public static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public static void EnsureNoCredentialLikeContent(params string?[] fragments)
    {
        foreach (var fragment in fragments)
        {
            if (fragment is not null && CredentialInputDetector.ContainsCredentialLikeContent(fragment))
            {
                throw new ExperienceValidationException(
                    "Experience was rejected because it appears to contain credential-like content.");
            }
        }
    }

    private static void ValidatePolicyVersion(string? value) =>
        ValidateText(value, nameof(ExperienceDraft.PolicyVersion), 64);

    private static void ValidateTimeline(DateTimeOffset? startedUtc, DateTimeOffset? completedUtc)
    {
        if (startedUtc is { } started && completedUtc is { } completed && completed < started)
        {
            throw new ExperienceValidationException("CompletedUtc must not be before StartedUtc.");
        }
    }

    private static void ValidateScore(int value, string name)
    {
        if (value is < 0 or > 100)
        {
            throw new ExperienceValidationException($"{name} must be between 0 and 100.");
        }
    }

    private static void ValidateContinuationToken(string? token)
    {
        if (token is not null && !ContinuationTokenPattern().IsMatch(token))
        {
            throw new ExperienceValidationException("continuationToken is invalid.");
        }
    }

    private static void ValidateDefined<T>(T value, string name) where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ExperienceValidationException($"{name} is invalid.");
        }
    }

    private static void ValidateId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaximumIdCharacters ||
            value.Any(char.IsControl))
        {
            throw new ExperienceValidationException($"{name} is invalid.");
        }
    }

    private static void ValidateOptionalText(string? value, string name, int maximumBytes)
    {
        if (value is not null)
        {
            ValidateText(value, name, maximumBytes);
        }
    }

    private static void ValidateText(string? value, string name, int maximumBytes)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ExperienceValidationException($"{name} is required.");
        }

        int bytes;
        try
        {
            bytes = StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            throw new ExperienceValidationException($"{name} is not valid Unicode.");
        }

        if (bytes > maximumBytes)
        {
            throw new ExperienceValidationException($"{name} exceeds the allowed size.");
        }
    }
}
