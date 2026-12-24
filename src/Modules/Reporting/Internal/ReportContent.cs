using System.Text.Json;
using TriageHub.BuildingBlocks.Persistence;

namespace TriageHub.Modules.Reporting.Internal;

/// <summary>One closed period to report on. A monthly and a funder report cover a calendar month, a weekly one Monday to Sunday.</summary>
internal sealed record ReportPeriod(string Kind, DateOnly From, DateOnly To)
{
    public const string Daily = "daily";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public const string Funder = "funder";

    private static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>
    /// The periods to look at when <paramref name="today"/> has begun: the last 14 days, 4 weeks and 2 months. A tablet can be
    /// offline for days, so recent periods are looked at again; an older report stays as it is.
    /// </summary>
    public static IReadOnlyList<ReportPeriod> Due(DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);
        return
        [
            .. Enumerable.Range(1, 14).Select(i => new ReportPeriod(Daily, today.AddDays(-i), today.AddDays(-i))),
            .. Enumerable.Range(1, 4).Select(i => new ReportPeriod(Weekly, monday.AddDays(-7 * i), monday.AddDays((-7 * i) + 6))),
            .. Enumerable.Range(1, 2).SelectMany(i => new[] { Monthly, Funder }.Select(kind => new ReportPeriod(kind, month.AddMonths(-i), month.AddMonths(1 - i).AddDays(-1)))),
        ];
    }

    public static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), Ist);

    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Ist).Date);

    /// <summary>
    /// The report shows the visits as they stood at this moment, 06:00 after the period, when the report is made. Never the
    /// clock: otherwise normal care after that would change the content, and each look would make a false revision.
    /// </summary>
    public DateTimeOffset JudgedAt => StartOf(To.AddDays(1)) + ReadyAt;

    /// <summary>When the reports of the day before are made (IST).</summary>
    public static readonly TimeSpan ReadyAt = TimeSpan.FromHours(6);

    public bool Holds(DateOnly day) => day >= From && day <= To;
}

/// <summary>One day at one site: from the daily rollup when there is one, else counted from the arrivals.</summary>
internal sealed record DayFigure(DateOnly Day, int Arrivals, int Triaged, int? Complete, int? RetriageDue, int? RetriageOnTime);

internal sealed record DayCount(DateOnly Day, int Arrivals);

internal sealed record RetriageFigure(int Due, int OnTime);

/// <summary>
/// A hospital's report. <see cref="Arrivals"/> is the true total; <see cref="Figures"/> come from the arrival records, which
/// are fewer where old days keep only a sample. The page then says "detail from N of M arrivals".
/// </summary>
internal sealed record SiteReport(int Layout, string SiteCode, string SiteName, int Arrivals, IReadOnlyList<DayCount> Days, SiteFigures Figures,
    int? StayedOver24h, RetriageFigure? Retriage, int TriageTargetMinutes)
{
    private static readonly TimeSpan LongStay = TimeSpan.FromHours(24);

    public static SiteReport From(ReportPeriod period, string code, string name, IReadOnlyDictionary<DateOnly, DayFigure> days, IReadOnlyCollection<Visit> visits)
    {
        var inPeriod = visits.Where(v => period.Holds(ReportPeriod.DayOf(v.ArrivedAt))).Select(v => v.AsAt(period.JudgedAt)).ToList();
        var figures = Enumerable.Range(0, period.To.DayNumber - period.From.DayNumber + 1).Select(i => period.From.AddDays(i))
            .Select(day => days.GetValueOrDefault(day) ?? new DayFigure(day, 0, 0, null, null, null)).ToList();
        // Only when every day with arrivals has the count: a sum over some of the days would look like the whole period.
        var busy = figures.Where(d => d.Arrivals > 0).ToList();
        var retriage = busy.Count > 0 && busy.All(d => d.RetriageDue is not null)
            ? new RetriageFigure(busy.Sum(d => d.RetriageDue!.Value), busy.Sum(d => d.RetriageOnTime ?? 0)) : null;
        return new(1, code, name, figures.Sum(d => d.Arrivals), [.. figures.Select(d => new DayCount(d.Day, d.Arrivals))],
            SiteFigures.From(inPeriod, period.JudgedAt),
            // Known by then for few of one day's patients, so the daily report does not say it.
            period.Kind == ReportPeriod.Daily ? null : inPeriod.Count(v => !v.BroughtDead && (v.EndedAt ?? period.JudgedAt) - v.ArrivedAt > LongStay),
            retriage, Targets.Triage);
    }
}

/// <summary>One hospital in the progress report: what the plan says and what is recorded. No comparison of study periods.</summary>
internal sealed record SiteProgress(string SiteCode, string SiteName, DateOnly? PlannedSwitch, DateOnly? PlanNow, DateOnly? Switched, int Arrivals,
    int ArrivalsToDate, int Triaged, int? Complete, int DaysWithArrivals);

/// <summary>
/// The progress report for the study's funder: recruitment, completeness of the records, and switches against the plan. How the
/// two study periods compare is a question for the analysis plan, so it is not here.
/// </summary>
internal sealed record FunderReport(int Layout, int Arrivals, int ArrivalsToDate, int Days, IReadOnlyList<SiteProgress> Sites);

internal static class ReportJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
