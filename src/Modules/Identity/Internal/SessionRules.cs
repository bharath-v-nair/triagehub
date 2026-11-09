using Microsoft.Extensions.Configuration;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>The sign-in numbers of ADR 0009 / CERT-In §5.6.1, from <c>Auth:*</c> settings, never above the 15-minute limit.</summary>
internal sealed class SessionRules(IConfiguration configuration)
{
    public const string DeviceCookie = "__Host-th_device";
    public const string SessionCookie = "__Host-th_session";
    public const int PinAttempts = 5;
    public const int MaxIdleSeconds = 15 * 60;

    /// <summary>The server asks for a fresh PIN or password after this long without a user action (<c>Auth:IdleMinutes</c>).</summary>
    public TimeSpan ServerIdle { get; } = TimeSpan.FromSeconds(Math.Min(configuration.GetValue("Auth:IdleMinutes", 15) * 60, MaxIdleSeconds));

    /// <summary>A full password sign-in is needed after this long.</summary>
    public TimeSpan Shift { get; } = TimeSpan.FromHours(12);

    public TimeSpan CodeLifetime { get; } = TimeSpan.FromMinutes(15);

    /// <summary>The role switcher exists only when <c>Demo:Mode</c> is true (ADR 0009); the route is not even mapped otherwise.</summary>
    public bool DemoMode { get; } = configuration.GetValue("Demo:Mode", false);

    private readonly IConfiguration _configuration = configuration;

    /// <summary>When the client hides patient data: per device kind, adjustable per deployment, at most the server limit.</summary>
    public int IdleHideSeconds(string kind) => Math.Min(MaxIdleSeconds, _configuration.GetValue($"Auth:IdleHideSeconds:{kind}", kind switch
    {
        "tablet" => 120,
        "display" or "wall_board" => 0,
        _ => 300,
    }));

    /// <summary>
    /// The site's default temperature unit for the triage form (ADR 0019 §9): <c>Sites:&lt;siteId&gt;:TemperatureUnit</c>, else
    /// <c>Triage:TemperatureUnit</c>, else °F (Indian practice). A configuration value until the admin screen S18 exists.
    /// </summary>
    public string TemperatureUnit(Guid siteId) =>
        (_configuration[$"Sites:{siteId}:TemperatureUnit"] ?? _configuration["Triage:TemperatureUnit"]) is "C" ? "C" : "F";
}
