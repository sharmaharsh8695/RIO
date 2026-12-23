using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Rio.Experience;

namespace Rio.Persistence;

/// <summary>
/// Issues and verifies opaque pagination continuation tokens. Each instance owns a random
/// in-memory HMAC-SHA-256 key for the lifetime of the store/runtime instance; the key is never
/// persisted, logged, or written to audit storage, and tokens issued before a runtime restart are
/// consequently rejected. The complete canonical token payload (version, token type tag, binding
/// fingerprint and offset) is authenticated before any offset is accepted.
/// </summary>
internal sealed class ContinuationTokenProtector
{
    private const string TokenVersion = "rio.continuation.v1";
    private const int KeySize = 32;
    private const int MacSize = 32;
    private const int MaximumTokenCharacters = 512;
    private const int MaximumOffset = 1_000_000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(KeySize);

    public string Issue(string tag, string binding, int offset)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentException.ThrowIfNullOrEmpty(binding);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, MaximumOffset);

        var payload = StrictUtf8.GetBytes(string.Concat(
            TokenVersion,
            "\n",
            tag,
            "\n",
            binding,
            "\n",
            offset.ToString(CultureInfo.InvariantCulture)));
        var mac = HMACSHA256.HashData(_key, payload);
        var wire = new byte[payload.Length + MacSize];
        payload.CopyTo(wire, 0);
        mac.CopyTo(wire, payload.Length);
        return Base64UrlEncode(wire);
    }

    public int Read(string? token, string tag, string binding)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentException.ThrowIfNullOrEmpty(binding);
        if (string.IsNullOrEmpty(token))
        {
            return 0;
        }

        if (token.Length > MaximumTokenCharacters)
        {
            throw InvalidToken();
        }

        byte[] wire;
        try
        {
            wire = Base64UrlDecodeStrict(token);
        }
        catch (FormatException)
        {
            throw InvalidToken();
        }

        if (wire.Length <= MacSize)
        {
            throw InvalidToken();
        }

        var payloadLength = wire.Length - MacSize;
        var payload = wire.AsSpan(0, payloadLength);
        var suppliedMac = wire.AsSpan(payloadLength, MacSize);
        Span<byte> expectedMac = stackalloc byte[MacSize];
        HMACSHA256.TryHashData(_key, payload, expectedMac, out var written);
        if (written != MacSize ||
            !CryptographicOperations.FixedTimeEquals(suppliedMac, expectedMac))
        {
            throw InvalidToken();
        }

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            throw InvalidToken();
        }

        var parts = decoded.Split('\n');
        if (parts.Length != 4 ||
            !string.Equals(parts[0], TokenVersion, StringComparison.Ordinal) ||
            !string.Equals(parts[1], tag, StringComparison.Ordinal) ||
            !string.Equals(parts[2], binding, StringComparison.Ordinal) ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
            offset is < 0 or > MaximumOffset)
        {
            throw InvalidToken();
        }

        return offset;
    }

    private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecodeStrict(string token)
    {
        foreach (var character in token)
        {
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-'))
            {
                throw new FormatException("Invalid base64url character.");
            }
        }

        if (token.Length % 4 == 1)
        {
            throw new FormatException("Invalid base64url length.");
        }

        var normalized = token.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');
        var bytes = Convert.FromBase64String(normalized);
        if (!string.Equals(Base64UrlEncode(bytes), token, StringComparison.Ordinal))
        {
            throw new FormatException("Non-canonical base64url encoding.");
        }

        return bytes;
    }

    private static ExperienceValidationException InvalidToken() =>
        new("continuationToken is invalid.");
}
