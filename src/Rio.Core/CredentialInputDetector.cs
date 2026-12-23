using System.Text.RegularExpressions;

namespace Rio.Core;

/// <summary>
/// Conservative local screening for common credential-shaped input. This is not a
/// general secret scanner and cannot guarantee recognition of arbitrary secrets.
/// </summary>
public static class CredentialInputDetector
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly Regex[] Patterns =
    [
        new(@"-----BEGIN (?:RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bBearer\s+(?=[A-Za-z0-9._~+/=-]{12,}\b)(?=[A-Za-z0-9._~+/=-]*[0-9._~+/=-])[A-Za-z0-9._~+/=-]{12,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
        new(@"(?i)\b(?:password|passwd|pwd|client_secret|clientsecret|api[_-]?key|access[_-]?token|auth[_-]?token|aws_secret_access_key|secret_access_key|account[_-]?key|storage[_-]?key|shared_access_signature|secret)\b\s*[""']?\s*[:=]\s*[""']?[^\s""',;]{4,}", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bAIza[0-9A-Za-z_-]{30,}\b", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bxox[baprs]-[A-Za-z0-9-]{20,}\b", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bsk-(?:proj-)?[A-Za-z0-9_-]{20,}\b", RegexOptions.CultureInvariant, MatchTimeout),
        new(@"\bASIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant, MatchTimeout)
    ];

    public static bool ContainsCredentialLikeContent(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        try
        {
            return Patterns.Any(pattern => pattern.IsMatch(text));
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed if screening cannot finish within its bounded budget.
            return true;
        }
    }
}
