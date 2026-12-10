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

/// <summary>
/// One triager's triages at one site on one IST day, as <see cref="LoweringDay"/>. <paramref name="Triager"/> is the stable
/// per-site code ("Nurse 07"): per site and role, staff are numbered by their first triage ever received there, so a code
/// never changes and never names anyone.
/// </summary>
public sealed record LoweringTriagerDay(Guid SiteId, DateOnly Day, string Triager, int Triages, int Lowered, IReadOnlyDictionary<string, int> Reasons);

/// <summary>The lowering rate (ADR 0023 §6). Counts only: no arrival, patient or staff field; a triager is a code.</summary>
public interface ILoweringCounts
{
    /// <summary>
    /// Every site in the caller's scope, IST days <paramref name="from"/> to <paramref name="to"/> inclusive; a day with no
    /// triage is left out. Triages of <paramref name="excludedArrivals"/> (training) are not counted.
    /// </summary>
    Task<IReadOnlyList<LoweringDay>> ByDayAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals, CancellationToken cancellationToken);

    /// <summary>As <see cref="ByDayAsync"/>, split by triager code (the ClinicalArchitect query; no screen ranks staff).</summary>
    Task<IReadOnlyList<LoweringTriagerDay>> ByTriagerAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedArrivals,
        CancellationToken cancellationToken);
}
