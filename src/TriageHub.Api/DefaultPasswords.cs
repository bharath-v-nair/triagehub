using Npgsql;

namespace TriageHub.Api;

/// <summary>
/// The passwords that <c>compose.yaml</c> uses on a developer's computer are public, so a Production start refuses them (ASVS
/// 13.2.3). The open demo (<c>Demo:Enabled</c>) holds demo data only and is left alone. The message names the setting, never the value.
/// </summary>
internal static class DefaultPasswords
{
    private static readonly string[] Public = ["app-local", "system-local", "analyst-local", "owner-local", "triagehub-local"];

    public static void Refuse(IConfiguration configuration, IHostEnvironment environment)
    {
        if (!environment.IsProduction() || configuration.GetValue("Demo:Enabled", false))
        {
            return;
        }

        foreach (var name in new[] { "Live", "System", "Analyst", "Pilot" })
        {
            if (configuration.GetConnectionString(name) is { Length: > 0 } text && Public.Contains(new NpgsqlConnectionStringBuilder(text).Password))
            {
                throw new InvalidOperationException($"ConnectionStrings__{name} has the public password of the local setup. Set your own before a Production start.");
            }
        }
    }
}
