namespace TriageHub.Modules.Triage.Contracts;

/// <summary>The lowering reasons of ADR 0023 §4, one list for the API, the form and the reports.</summary>
public static class LoweringReasons
{
    public const string Other = "other";

    public static readonly IReadOnlyList<string> Codes =
        ["remeasured_normal", "normal_for_patient", "wrong_reading", "doctor_advised", "clinical_judgement", Other];
}

/// <summary>
/// One site's triages on one IST day (by clinical time): how many, how many were lowered (a less urgent zone than the
/// rules' suggestion; incomplete counts as Yellow), and the lowered ones by reason code (every code present, 0 when none).
/// </summary>
public sealed record LoweringDay(Guid SiteId, DateOnly Day, int Triages, int Lowered, IReadOnlyDictionary<string, int> Reasons);

/// <summary>The lowering rate for the S8 overview (ADR 0023 §6). Counts only: no arrival, patient or staff field.</summary>
public interface ILoweringCounts
{
    /// <summary>
    /// Every site in the caller's scope, IST days <paramref name="from"/> to <paramref name="to"/> inclusive; a day with no
    /// triage is left out. Triages of <paramref name="excludedArrivals"/> (training) are not counted.
    /// </summary>
    Task<IReadOnlyList<LoweringDay>> ByDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals, CancellationToken cancellationToken);
}
