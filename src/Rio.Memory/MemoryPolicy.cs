using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Rio.Core;

namespace Rio.Memory;

/// <summary>
/// Deterministic M1a memory policy: classification/source binding, confidence ceilings, retention
/// metadata, text bounds, credential screening and wire-name conversion. The policy never promotes
/// a model candidate by itself and never treats an intention or an external claim as a fact.
/// </summary>
public static partial class MemoryPolicy
{
    public const string CurrentPolicyVersion = "m1a-v1";

    public const int MaximumContentBytes = 4_096;

    public const int MaximumKeyBytes = 256;

    public const int MaximumObjectBytes = 4_096;

    public const int MaximumReferenceBytes = 512;

    public const int MaximumEntities = 32;

    public const int MaximumEvidencePerItem = 64;

    public const int DefaultListLimit = 50;

    public const int MaximumListLimit = 200;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex(@"(?<=[a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex PascalBoundary();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationIdPattern();

    [GeneratedRegex("^[a-z][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonCodePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}\\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex ExportNamePattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexPattern();

    public static int MaximumConfidence(EpistemicClass epistemicClass) => epistemicClass switch
    {
        EpistemicClass.ConfirmedUserFact => 100,
        EpistemicClass.UserPreference => 100,
        EpistemicClass.VerifiedTaskOutcome => 100,
        EpistemicClass.UserIntention => 90,
        EpistemicClass.ExternalClaim => 60,
        EpistemicClass.ModelInferredCandidate => 50,
        EpistemicClass.UnknownConflicting => 40,
        _ => throw new ArgumentOutOfRangeException(nameof(epistemicClass))
    };

    public static MemoryStatus DefaultStatus(EpistemicClass epistemicClass) => epistemicClass switch
    {
        EpistemicClass.ModelInferredCandidate => MemoryStatus.Candidate,
        EpistemicClass.ExternalClaim => MemoryStatus.Candidate,
        EpistemicClass.UnknownConflicting => MemoryStatus.Candidate,
        _ => MemoryStatus.Active
    };

    /// <summary>Only these classes may be the target of an application-owned promotion.</summary>
    public static bool IsPromotionTarget(EpistemicClass epistemicClass) =>
        epistemicClass is EpistemicClass.ConfirmedUserFact or
            EpistemicClass.UserPreference or
            EpistemicClass.VerifiedTaskOutcome;

    /// <summary>
    /// Supersession ordering. Fact, preference and verified outcome are equivalent; an intention is
    /// weaker; external/unknown are weaker still; a model candidate is the weakest. A correction may
    /// not lower a record below its current class.
    /// </summary>
    public static int EpistemicRank(EpistemicClass epistemicClass) => epistemicClass switch
    {
        EpistemicClass.ConfirmedUserFact => 3,
        EpistemicClass.UserPreference => 3,
        EpistemicClass.VerifiedTaskOutcome => 3,
        EpistemicClass.UserIntention => 2,
        EpistemicClass.ExternalClaim => 1,
        EpistemicClass.UnknownConflicting => 1,
        EpistemicClass.ModelInferredCandidate => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(epistemicClass))
    };

    public static bool IsTrustedSource(MemorySourceTrust trust) =>
        trust is MemorySourceTrust.TrustedUser or MemorySourceTrust.System;

    public static DateTimeOffset? ComputeExpiry(RetentionClass retentionClass, DateTimeOffset now) =>
        retentionClass switch
        {
            RetentionClass.Short => now.AddDays(30),
            RetentionClass.Standard => now.AddDays(365),
            RetentionClass.Long => now.AddYears(5),
            RetentionClass.Permanent => null,
            RetentionClass.Ephemeral => throw new MemoryValidationException(
                "Ephemeral working memory is not stored as a durable memory item."),
            _ => throw new ArgumentOutOfRangeException(nameof(retentionClass))
        };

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

    public static void ValidateDraft(MemoryDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateScopeId(draft.ScopeId);
        ValidateContent(draft.Content, nameof(draft.Content));
        ValidateOptionalKey(draft.Subject, nameof(draft.Subject));
        ValidateOptionalKey(draft.Predicate, nameof(draft.Predicate));
        ValidateObjectJson(draft.ObjectJson);
        ValidateScore(draft.Importance, nameof(draft.Importance));
        ValidateScore(draft.Confidence, nameof(draft.Confidence));
        ValidateSensitivity(draft.Sensitivity, draft.SourceTrust);
        ValidateRetention(draft.RetentionClass);
        ValidateSourceBinding(draft.EpistemicClass, draft.SourceKind, draft.SourceTrust,
            draft.ExtractionMethod, draft.ModelRef);
        ValidateConfidenceCeiling(draft.EpistemicClass, draft.Confidence);
        ValidateValidity(draft.ValidFromUtc, draft.ValidToUtc);
        ValidateReference(draft.SourceRef, nameof(draft.SourceRef));
        ValidateReference(draft.ModelRef, nameof(draft.ModelRef));
        ValidateHash(draft.SourceHash, nameof(draft.SourceHash));
        ValidatePolicyVersion(draft.PolicyVersion);
        if (draft.EntityIds is { Count: > MaximumEntities })
        {
            throw new MemoryValidationException("Too many entity references were supplied.");
        }

        foreach (var evidence in draft.Evidence ?? [])
        {
            ValidateEvidenceDraft(evidence);
        }

        EnsureNoCredentialLikeContent(draft.Content, draft.Subject, draft.Predicate,
            RawObjectJson(draft.ObjectJson), draft.SourceRef, draft.ModelRef, draft.PolicyVersion);
    }

    public static void ValidateEdit(MemoryEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ValidateContent(edit.Content, nameof(edit.Content));
        ValidateOptionalKey(edit.Subject, nameof(edit.Subject));
        ValidateOptionalKey(edit.Predicate, nameof(edit.Predicate));
        ValidateObjectJson(edit.ObjectJson);
        if (edit.Importance is { } importance)
        {
            ValidateScore(importance, nameof(edit.Importance));
        }

        if (edit.Confidence is { } confidence)
        {
            ValidateScore(confidence, nameof(edit.Confidence));
        }

        if (edit.RetentionClass is { } retention)
        {
            ValidateRetention(retention);
        }

        ValidateReasonCode(edit.ReasonCode);
        EnsureNoCredentialLikeContent(edit.Content, edit.Subject, edit.Predicate,
            RawObjectJson(edit.ObjectJson));
    }

    public static void ValidateEvidenceDraft(MemoryEvidenceDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateReference(draft.SourceRef, nameof(draft.SourceRef));
        ValidateHash(draft.FragmentHash, nameof(draft.FragmentHash));

        // Evidence references are opaque locators supplied by callers; they must never be a place to
        // smuggle credential-like content past the screening applied to memory text fields.
        EnsureNoCredentialLikeContent(draft.SourceRef);
    }

    public static void ValidateSourceBinding(
        EpistemicClass epistemicClass,
        MemorySourceKind sourceKind,
        MemorySourceTrust sourceTrust,
        MemoryExtractionMethod extractionMethod,
        string? modelRef)
    {
        if (modelRef is not null && extractionMethod != MemoryExtractionMethod.ModelAssisted)
        {
            throw new MemoryValidationException(
                "A model reference is only valid for model-assisted extraction.");
        }

        switch (epistemicClass)
        {
            case EpistemicClass.ConfirmedUserFact:
            case EpistemicClass.UserIntention:
            case EpistemicClass.UserPreference:
                if (sourceTrust != MemorySourceTrust.TrustedUser ||
                    sourceKind is not (MemorySourceKind.UserExplicit or MemorySourceKind.Conversation))
                {
                    throw new MemoryValidationException(
                        "User facts, intentions and preferences require an explicit trusted user source.");
                }

                break;

            case EpistemicClass.VerifiedTaskOutcome:
                if (sourceTrust != MemorySourceTrust.System ||
                    sourceKind != MemorySourceKind.TaskOutcome)
                {
                    throw new MemoryValidationException(
                        "A verified task outcome requires application-owned task evidence.");
                }

                break;

            case EpistemicClass.ExternalClaim:
                if (sourceTrust != MemorySourceTrust.UntrustedExternal)
                {
                    throw new MemoryValidationException(
                        "External claims must retain untrusted external provenance.");
                }

                break;

            case EpistemicClass.ModelInferredCandidate:
                if (sourceTrust != MemorySourceTrust.ModelInferred ||
                    extractionMethod != MemoryExtractionMethod.ModelAssisted)
                {
                    throw new MemoryValidationException(
                        "Model-inferred candidates require model provenance and extraction.");
                }

                break;

            case EpistemicClass.UnknownConflicting:
                if (sourceTrust == MemorySourceTrust.ModelInferred &&
                    extractionMethod != MemoryExtractionMethod.ModelAssisted)
                {
                    throw new MemoryValidationException(
                        "Model-inferred evidence must be recorded as model-assisted.");
                }

                break;

            default:
                throw new MemoryValidationException("Unknown epistemic class.");
        }

        if (extractionMethod == MemoryExtractionMethod.UserCreated &&
            sourceTrust != MemorySourceTrust.TrustedUser)
        {
            throw new MemoryValidationException("User-created memory must have a trusted user source.");
        }

        if (extractionMethod == MemoryExtractionMethod.ModelAssisted &&
            epistemicClass != EpistemicClass.ModelInferredCandidate)
        {
            throw new MemoryValidationException(
                "Model-assisted extraction may only create a model-inferred candidate.");
        }
    }

    public static void ValidateConfidenceCeiling(EpistemicClass epistemicClass, int confidence)
    {
        if (confidence > MaximumConfidence(epistemicClass))
        {
            throw new MemoryValidationException(
                "Confidence exceeds the ceiling for the epistemic class without promotion.");
        }
    }

    public static void ValidateSensitivity(MemorySensitivity sensitivity, MemorySourceTrust trust)
    {
        if (sensitivity != MemorySensitivity.Normal && trust != MemorySourceTrust.TrustedUser)
        {
            throw new MemoryValidationException(
                "Personal or sensitive memory requires an explicit trusted user action.");
        }
    }

    public static void ValidateRetention(RetentionClass retentionClass)
    {
        if (retentionClass == RetentionClass.Ephemeral)
        {
            throw new MemoryValidationException(
                "Ephemeral working memory is not stored as a durable memory item.");
        }
    }

    public static void ValidateValidity(DateTimeOffset? validFromUtc, DateTimeOffset? validToUtc)
    {
        if (validFromUtc is { } from && validToUtc is { } to && to <= from)
        {
            throw new MemoryValidationException("Validity end must be after validity start.");
        }
    }

    public static void ValidateScore(int value, string name)
    {
        if (value is < 0 or > 100)
        {
            throw new MemoryValidationException($"{name} must be between 0 and 100.");
        }
    }

    public static void ValidateScopeId(string? scopeId)
    {
        ValidateOpaqueId(scopeId, "scopeId");
    }

    public static void ValidateMemoryId(string? memoryId)
    {
        ValidateOpaqueId(memoryId, "memoryId");
    }

    public static void ValidateOperationId(string? operationId)
    {
        if (string.IsNullOrWhiteSpace(operationId) || !OperationIdPattern().IsMatch(operationId))
        {
            throw new MemoryValidationException("operationId is invalid.");
        }
    }

    public static void ValidateReasonCode(string? reasonCode)
    {
        if (string.IsNullOrWhiteSpace(reasonCode) || !ReasonCodePattern().IsMatch(reasonCode))
        {
            throw new MemoryValidationException("reasonCode is invalid.");
        }
    }

    public static void ValidateExportName(string? destinationName)
    {
        if (string.IsNullOrWhiteSpace(destinationName) || !ExportNamePattern().IsMatch(destinationName) ||
            destinationName.Contains("..", StringComparison.Ordinal))
        {
            throw new MemoryValidationException("Export destinationName is invalid.");
        }
    }

    public static void ValidateLimit(int limit, int maximum)
    {
        if (limit < 1 || limit > maximum)
        {
            throw new MemoryValidationException("limit is outside the allowed range.");
        }
    }

    public static void ValidateReference(string? value, string name)
    {
        if (value is not null)
        {
            ValidateText(value, name, MaximumReferenceBytes);
        }
    }

    /// <summary>
    /// Source and evidence fragment hashes are SHA-256 digests (<see cref="Hash"/>): exactly 64
    /// hexadecimal characters. Arbitrary text is never accepted as a hash. A null value is allowed
    /// where the field is optional and the application derives the digest itself.
    /// </summary>
    public static void ValidateHash(string? value, string name)
    {
        if (value is not null && !Sha256HexPattern().IsMatch(value))
        {
            throw new MemoryValidationException(
                $"{name} must be a 64-character hexadecimal SHA-256 digest.");
        }
    }

    private static void ValidateOpaqueId(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            value.Any(char.IsControl))
        {
            throw new MemoryValidationException($"{name} is invalid.");
        }
    }

    private static void ValidateContent(string? content, string name)
    {
        ValidateText(content, name, MaximumContentBytes);
    }

    private static void ValidateOptionalKey(string? value, string name)
    {
        if (value is not null)
        {
            ValidateText(value, name, MaximumKeyBytes);
        }
    }

    private static void ValidatePolicyVersion(string? value)
    {
        ValidateText(value, nameof(MemoryDraft.PolicyVersion), 64);
    }

    private static void ValidateObjectJson(System.Text.Json.JsonElement? value)
    {
        var raw = RawObjectJson(value);
        if (raw is not null)
        {
            ValidateText(raw, nameof(MemoryDraft.ObjectJson), MaximumObjectBytes);
        }
    }

    private static string? RawObjectJson(System.Text.Json.JsonElement? value) =>
        value is { ValueKind: not System.Text.Json.JsonValueKind.Undefined } element
            ? element.GetRawText()
            : null;

    private static void ValidateText(string? value, string name, int maximumBytes)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new MemoryValidationException($"{name} is required.");
        }

        int bytes;
        try
        {
            bytes = StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            throw new MemoryValidationException($"{name} is not valid Unicode.");
        }

        if (bytes > maximumBytes)
        {
            throw new MemoryValidationException($"{name} exceeds the allowed size.");
        }
    }

    public static void EnsureNoCredentialLikeContent(params string?[] fragments)
    {
        foreach (var fragment in fragments)
        {
            if (fragment is not null && CredentialInputDetector.ContainsCredentialLikeContent(fragment))
            {
                throw new MemoryValidationException(
                    "Memory was rejected because it appears to contain credential-like content.");
            }
        }
    }

    public static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
