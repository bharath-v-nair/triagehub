using TriageHub.Modules.Identity.Contracts;
using TriageHub.Modules.Trial.Internal.Practice;

namespace TriageHub.Modules.Trial.Internal.Readiness;

/// <summary>One line of a fact: what is needed, whether it is there, and the names or numbers behind it.</summary>
internal sealed record FactLine(string What, bool Ok, string Detail);

/// <param name="Kind">people, devices, training or network.</param>
internal sealed record Fact(string Kind, bool Ok, IReadOnlyList<FactLine> Lines);

/// <summary>A device's newest connection check.</summary>
internal sealed record LatestCheck(Guid DeviceId, DateTimeOffset At, int Sent, int Failed, int? P95Ms, bool Passed);

/// <summary>
/// The four facts of ADR 0043, computed at each reading. Missing data is never "ok": a hospital with no staff, no device or no
/// check is not ready.
/// </summary>
internal static class ReadinessFacts
{
    public static readonly TimeSpan SeenWithin = TimeSpan.FromHours(24);
    public static readonly TimeSpan CheckedWithin = TimeSpan.FromDays(7);

    private static readonly (string Role, string What)[] Roles =
        [("DEO", "Registration operator"), ("Nurse", "Triage nurse"), ("Doctor", "ED doctor"), ("HospitalManager", "Hospital manager")];

    private static readonly (string Kind, string What)[] Devices =
        [("desk", "Registration desk"), ("tablet", "Triage tablet"), ("workstation", "Doctor workstation"), ("display", "Waiting-room screen")];

    private static readonly string[] Checked = ["desk", "tablet", "workstation"];

    /// <param name="passed">The practice patients each person passed.</param>
    public static IReadOnlyList<Fact> Of(
        IReadOnlyCollection<SiteStaff> staff, IReadOnlyCollection<DeviceStatus> devices,
        IReadOnlyDictionary<Guid, int> passed, IReadOnlyDictionary<Guid, LatestCheck> checks, DateTimeOffset now) =>
        [
            FactOf("people", Roles.Select(r => Person(r.What, staff.Count(s => s.Role == r.Role)))),
            FactOf("devices", Devices.Select(d => Device(d.What, [.. devices.Where(x => x.Kind == d.Kind)], now))),
            FactOf("training", staff.Where(s => s.Role is "Nurse" or "Doctor").DistinctBy(s => s.StaffId).Select(s => Trained(s, passed.GetValueOrDefault(s.StaffId)))),
            FactOf("network", devices.Where(d => Checked.Contains(d.Kind)).Select(d => Connection(d, checks.GetValueOrDefault(d.Id), now))),
        ];

    /// <summary>No lines means nothing to be ready with, so the fact is open.</summary>
    private static Fact FactOf(string kind, IEnumerable<FactLine> lines)
    {
        FactLine[] all = [.. lines];
        return new Fact(kind, all.Length > 0 && all.All(l => l.Ok), all);
    }

    private static FactLine Person(string what, int count) => new(what, count > 0, count == 0 ? "nobody yet" : $"{count} active");

    private static FactLine Device(string what, IReadOnlyCollection<DeviceStatus> devices, DateTimeOffset now)
    {
        var seen = devices.Count(d => now - d.LastSeenAt <= SeenWithin);
        return new(what, seen > 0, devices.Count == 0 ? "none registered" : $"{seen} of {devices.Count} seen in the last 24 hours");
    }

    private static FactLine Trained(SiteStaff person, int passed)
    {
        var needed = PracticeCases.All.Count;
        return new(person.DisplayName, passed >= needed, $"{Math.Min(passed, needed)} of {needed} practice patients passed");
    }

    private static FactLine Connection(DeviceStatus device, LatestCheck? check, DateTimeOffset now) => check switch
    {
        null => new(device.Label, false, "not checked"),
        _ when now - check.At > CheckedWithin => new(device.Label, false, "last check is older than 7 days"),
        { Failed: > 0 } => new(device.Label, false, $"{check.Failed} of {check.Sent} requests lost"),
        { Passed: false } => new(device.Label, false, $"too slow: 95% answered within {check.P95Ms} ms, the limit is {PracticeEndpoints.SlowMs} ms"),
        _ => new(device.Label, true, $"95% answered within {check.P95Ms} ms, none lost"),
    };
}
