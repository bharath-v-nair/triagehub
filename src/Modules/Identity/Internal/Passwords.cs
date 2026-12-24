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
}
