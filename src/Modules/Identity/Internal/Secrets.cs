using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>Random tokens, one-way hashes of them, and the TOTP check. Nothing here logs.</summary>
internal static class Secrets
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>256 random bits, URL-safe: device credentials, session tokens, pairing secrets.</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>SHA-256 as lower-case hex. Enough for values with 256 random bits; codes are short-lived and rate limited.</summary>
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string NewCode(int digits) =>
        string.Concat(Enumerable.Range(0, digits).Select(_ => RandomNumberGenerator.GetInt32(10).ToString()));

    public static string NewTotpSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

    /// <summary>RFC 6238 (HMAC-SHA1, 30 s steps, 6 digits), accepting the previous and next step for clock drift. Returns the step of the code, or null when it is wrong.</summary>
    public static long? TotpStep(string secret, string? code, DateTimeOffset now)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit) || Base32Decode(secret) is not { } key)
        {
            return null;
        }

        var step = now.ToUnixTimeSeconds() / 30;
        long? matched = null;
        for (var offset = -1; offset <= 1; offset++)
        {
            // Compare every step so the time taken does not show which one matched.
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(TotpCode(key, step + offset)), Encoding.ASCII.GetBytes(code)))
            {
                matched = step + offset;
            }
        }

        return matched;
    }

    private static string TotpCode(byte[] key, long step)
    {
        var counter = BitConverter.GetBytes(step);
        Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0xF;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    private static string Base32Encode(byte[] bytes)
    {
        var bits = string.Concat(bytes.Select(b => Convert.ToString(b, 2).PadLeft(8, '0')));
        return string.Concat(Enumerable.Range(0, bits.Length / 5).Select(i => Base32Alphabet[Convert.ToInt32(bits.Substring(i * 5, 5), 2)]));
    }

    private static byte[]? Base32Decode(string secret)
    {
        if (secret.Length == 0 || secret.Any(c => Base32Alphabet.IndexOf(c) < 0))
        {
            return null;
        }

        var bits = string.Concat(secret.Select(c => Convert.ToString(Base32Alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2))];
    }
}
