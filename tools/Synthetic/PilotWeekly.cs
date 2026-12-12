using System.Text.Json.Nodes;

namespace TriageHub.Synthetic;

/// <summary>The chapter 1 dashboard measures over a run of pilot weeks (one week, or the 4 paper weeks).</summary>
/// <param name="Coverage">App-triaged ÷ arrivals in live shifts; null when no shift was live.</param>
/// <param name="Completeness">Triage records with all 5 vitals (RR, SpO2, HR, systolic BP, temperature) ÷ triage records.</param>
/// <param name="MedianTriageMinutes">Arrival (OP ticket) to the "Triaged at" time; late entries and missing paper times left out.</param>
/// <param name="DuplicateShare">Records flagged as a possible duplicate ÷ app-triaged arrivals.</param>
public sealed record PilotWeek(int FromWeek, int ToWeek, int Arrivals, double? Coverage, double? NightCoverage, double? Completeness,
    double? MedianTriageMinutes, double? DuplicateShare, int RangeWarnings, int Outages);

/// <summary>
/// Measures the simulated pilot the way the weekly report does (ADR 0030), from what the rows hold: flags, times and inputs.
/// The same definitions are written in the ADR so a SQL report over the loaded rows gives the same numbers.
/// </summary>
public static class PilotWeekly
{
    public static PilotWeek Measure(IReadOnlyList<SyntheticArrival> arrivals, IReadOnlyList<PilotIncident> incidents, Parameters parameters, int fromWeek, int toWeek)
    {
        bool InRange(int week) => week >= fromWeek && week <= toWeek;
        var all = arrivals.Where(a => InRange(PilotB.Week(a.TokenDay))).ToArray();
        var real = all.Where(a => !a.Flags.Contains(PilotB.DuplicateFlag)).ToArray();
        var triages = real.Select(a => a.Triage).OfType<SyntheticTriage>().ToArray();
        var app = real.Where(a => a.Triage is { } t && !t.Flags.Contains(PilotB.PaperFlag)).Select(a => a.Id).ToHashSet();
        var shifts = PilotB.LiveShifts(parameters);
        var live = real.Where(a => PilotB.Live(shifts, a.ArrivedAt)).ToArray();
        var night = live.Where(a => Doctors.ShiftAt(a.ArrivedAt).Shift == 2).ToArray();
        var timed = real.Where(a => a.Triage is { } t && !t.Flags.Contains(PilotB.LateFlag) && !t.Flags.Contains(PilotB.TimeMissingFlag))
            .Select(a => (a.Triage!.ClinicalAt - a.ArrivedAt).TotalMinutes).Order().ToArray();
        return new(fromWeek, toWeek, real.Length,
            Share(live.Count(a => app.Contains(a.Id)), live.Length),
            Share(night.Count(a => app.Contains(a.Id)), night.Length),
            Share(triages.Count(Complete), triages.Length),
            timed.Length == 0 ? null : Math.Round(timed.Length % 2 == 1 ? timed[timed.Length / 2] : (timed[timed.Length / 2 - 1] + timed[timed.Length / 2]) / 2, 2),
            app.Count == 0 ? null : Share(all.Length - real.Length, app.Count),
            triages.Count(t => t.Flags.Contains(PilotB.RangeFlag)),
            incidents.Count(i => PilotB.OutageKinds.Contains(i.Kind) && InRange(PilotB.Week(i.From))));
    }

    /// <summary>All 5 vitals recorded as numbers ("not measured" counts as missing).</summary>
    public static bool Complete(SyntheticTriage triage)
    {
        var inputs = JsonNode.Parse(triage.Inputs)!.AsObject();
        return PilotB.Vitals.All(v => inputs[v] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.Number);
    }

    private static double? Share(int part, int whole) => whole == 0 ? null : Math.Round((double)part / whole, 4);
}
