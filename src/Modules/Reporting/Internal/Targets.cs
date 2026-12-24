namespace TriageHub.Modules.Reporting.Internal;

/// <summary>
/// Minutes a patient should wait at most, provisional until the trial's protocol sets them: triage from ADR 0024 §3, a doctor
/// from ADR 0019 §2. The web board has the same numbers (<c>TARGET_MIN</c> in <c>board.ts</c>).
/// </summary>
internal static class Targets
{
    public const int Triage = 10;

    public static readonly string[] Zones = ["red", "yellow", "green"];

    public static int? Doctor(string? zone) => zone switch { "red" => 10, "yellow" => 30, "green" => 120, _ => null };

    /// <summary>
    /// The zone a wait is measured against: the most urgent of the zone given and what the rules said on the device and on the
    /// server (ADR 0019 §5).
    /// "Incomplete" rules mean Yellow at least (ADR 0023), so missing data never gives a patient more time.
    /// </summary>
    public static string? Measured(string? given, params IEnumerable<string?> rules) =>
        rules.Select(r => r == "incomplete" ? "yellow" : r).Prepend(given).MinBy(Rank);

    /// <summary>Whole minutes, as the board counts them: a clock difference never gives a negative wait.</summary>
    public static int Minutes(DateTimeOffset from, DateTimeOffset to) => Math.Max(0, (int)Math.Floor((to - from).TotalMinutes));

    /// <summary>The lower median, as <c>percentile_disc(0.5)</c>; null when there is nothing to measure.</summary>
    public static int? Median(IEnumerable<int> minutes)
    {
        var sorted = minutes.Order().ToList();
        return sorted.Count == 0 ? null : sorted[(sorted.Count - 1) / 2];
    }

    private static int Rank(string? zone) => zone switch { "red" => 0, "yellow" => 1, "green" => 2, _ => 3 };
}
