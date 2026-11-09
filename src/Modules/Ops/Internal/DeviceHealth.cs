using TriageHub.Modules.Identity.Contracts;

namespace TriageHub.Modules.Ops.Internal;

/// <summary>
/// The N33 alert (ADR 0015 B6, hazard H19): a device's oldest unsent command is <see cref="AlertAfter"/> old. That covers both
/// cases B6 names: a device that reported a backlog and has not been seen since (its oldest command keeps ageing), and a device
/// still in touch whose commands are stuck (401 after idle, a server rejection). A device that went offline before reporting any
/// backlog cannot be seen from here: its own 60 s alarm covers it (sync worker).
/// </summary>
internal static class DeviceHealth
{
    public static readonly TimeSpan AlertAfter = TimeSpan.FromMinutes(10);

    public const string Alert = "alert";
    public const string Unsent = "unsent";
    public const string NeverSeen = "never_seen";
    public const string Ok = "ok";

    /// <summary>Sort order on the screen: alerts, then devices sending, then the rest.</summary>
    public static int Rank(string status) => status switch { Alert => 0, Unsent => 1, Ok => 2, _ => 3 };

    /// <summary><c>alert</c>, <c>unsent</c>, <c>never_seen</c> or <c>ok</c>. Fail safe: a backlog with no known age alerts.</summary>
    public static string Status(DeviceStatus device, DateTimeOffset now) => device switch
    {
        { Backlog: > 0, OldestUnsentAt: null } => Alert,
        { Backlog: > 0, OldestUnsentAt: { } oldest } => now - oldest >= AlertAfter ? Alert : Unsent,
        { LastSeenAt: null } => NeverSeen,
        _ => Ok,
    };

    public static int? Seconds(DateTimeOffset? since, DateTimeOffset now) => since is { } at ? Math.Max(0, (int)(now - at).TotalSeconds) : null;
}
