using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// The one hasher of passwords and shift PINs: PBKDF2 with HMAC-SHA-512 and the rounds that OWASP ASVS 5.0, appendix C, asks for.
/// The hash holds its own rounds, so an older one still verifies; sign-in then stores it again with these.
/// </summary>
internal static class Passwords
{
    public const int Rounds = 210_000;

    public static readonly PasswordHasher<string> Hasher = new(Options.Create(new PasswordHasherOptions { IterationCount = Rounds }));

    /// <summary>The rounds that a hash was made with: bytes 5 to 8 of the framework's format, after the version and the kind of HMAC.</summary>
    public static int RoundsOf(string hash) =>
        Convert.FromBase64String(hash) is { Length: > 9 } bytes && bytes[0] == 1 ? (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)) : Rounds;

    /// <summary>
    /// Verifies, and gives a wrong password on an older hash the rounds that are missing. Else a quick refusal would tell an
    /// existing user from an unknown name.
    /// </summary>
    public static PasswordVerificationResult Verify(string userName, string hash, string password)
    {
        var result = Hasher.VerifyHashedPassword(userName, hash, password);
        if (result == PasswordVerificationResult.Failed && RoundsOf(hash) is var rounds && rounds < Rounds)
        {
            Rfc2898DeriveBytes.Pbkdf2(password, new byte[16], Rounds - rounds, HashAlgorithmName.SHA512, 32);
        }

        return result;
    }
}
