using System.Globalization;

namespace TriageHub.Modules.Triage.Internal;

/// <summary>
/// The two times (ADR 0005; review S3): <c>performedAt</c> in the body is when it happened by the device clock, and
/// <c>X-Device-Time</c> is the device clock when the command was sent. Skew = device time − server time; over 2 minutes,
/// the clinical time is corrected by the skew and flagged. A time more than 2 minutes old with no readable device clock
/// cannot be checked, so it is flagged. A clinical time in the future is never trusted.
/// </summary>
internal static class ClinicalTime
{
    public const string DeviceTimeHeader = "X-Device-Time";

    private static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(2);

    public static DateTimeOffset Resolve(DateTimeOffset performedAt, string? deviceTime, DateTimeOffset now, List<string> flags)
    {
        var at = performedAt;
        if (DateTimeOffset.TryParse(deviceTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var device) && (device - now).Duration() > MaxSkew)
        {
            at = performedAt - (device - now);
            flags.Add("clock_skew");
        }
        else if (device == default && now - performedAt > MaxSkew)
        {
            flags.Add("device_time_missing");
        }

        if (at > now + MaxSkew)
        {
            flags.Add("performed_at_in_future");
            return now;
        }

        return at;
    }
}

/// <summary>
/// Re-triage timer state from the due time (review S12). One pure rule, so the client (step 1.8) can compute the same
/// state offline from <c>nextRetriageDueAt</c>: due soon 5 minutes before, overdue at the due time, critical 15 minutes after.
/// </summary>
internal static class RetriageTimer
{
    public static readonly TimeSpan DueSoon = TimeSpan.FromMinutes(5);

    /// <summary>The longest re-triage interval in the G.O. (Green); no due time is ever later than this after the latest triage.</summary>
    public static readonly TimeSpan LongestInterval = TimeSpan.FromMinutes(60);

    private static readonly TimeSpan Critical = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The due time the re-triage list and the checker use, failing safe (CONTRIBUTING.md): no due time → due from the latest
    /// triage (long overdue when even that is missing); a due time later than <see cref="LongestInterval"/> after it is pulled in.
    /// </summary>
    public static DateTimeOffset EffectiveDue(DateTimeOffset? nextDueAt, DateTimeOffset? latestTriageAt)
    {
        var due = nextDueAt ?? latestTriageAt ?? DateTimeOffset.UnixEpoch;
        return latestTriageAt is { } at && at + LongestInterval < due ? at + LongestInterval : due;
    }

    public static string State(DateTimeOffset dueAt, DateTimeOffset now) =>
        now < dueAt - DueSoon ? "on_time" : now < dueAt ? "due_soon" : now < dueAt + Critical ? "overdue" : "critical";
}
