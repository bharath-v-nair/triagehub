namespace TriageHub.Modules.Research.Internal;

/// <summary>
/// One data quality check over the reporting copy (<c>v</c>). <paramref name="Rule"/> and <paramref name="Value"/> are fixed SQL
/// from this file, never text from a request.
/// </summary>
/// <param name="Kind">missing, impossible, late or duplicate.</param>
/// <param name="Value">The doubtful value as text; null SQL when the value is missing.</param>
internal sealed record Check(string Code, string Kind, string Field, string Rule, string Value = "null::text")
{
    /// <summary>The rule, for a record whose question about it is not settled yet by a closed data query.</summary>
    public string Found => $"({Rule}) and not ('{Code}' = any (v.resolved_checks))";
}

/// <summary>
/// The check catalogue (LLD phase 2 §4). The checks read values, never the validation flags the application set: a check that
/// read those would only repeat them. Limits are what can be true of a person at all, not clinical limits.
/// </summary>
internal static class Checks
{
    /// <summary>A triage received this long after its clinical time counts as entered late.</summary>
    public const int LateMinutes = 60;

    /// <summary>The same person registered again at the site within this time is one visit entered twice.</summary>
    public const int DuplicateMinutes = 30;

    /// <summary>Two entries of one paper form that nobody has settled. Settling the form ends the finding; an answer does not.</summary>
    public const string EntriesDiffer = "paper_entries_differ";

    // A paper form can show a triage without its time.
    private const string Triaged = "(v.triaged_at is not null or v.source = 'paper' and v.triage_count > 0)";

    public static readonly IReadOnlyList<Check> All =
    [
        new("temperature_missing", "missing", "temperature_c", $"{Triaged} and v.temperature_c is null and not v.temperature_not_measured"),
        MissingVital("respiratory_rate"),
        MissingVital("spo2"),
        MissingVital("heart_rate"),
        MissingVital("systolic_bp"),
        new("phone_reason_missing", "missing", "phone_reason", "v.phone_reason_missing"),
        new("override_reason_missing", "missing", "override_reason", "v.override_reason_missing"),
        // A paper form can leave a time blank, and its two entries can differ (ADR 0045).
        new("arrival_time_missing", "missing", "arrived_at", "v.source = 'paper' and v.arrived_at is null"),
        // A time that the site could not confirm leaves a gap that is not asked about again.
        new("triage_time_missing", "missing", "triaged_at",
            "v.source = 'paper' and v.triage_count > 0 and v.triaged_at is null and not ('triage_before_arrival' = any (v.resolved_checks))"),
        new(EntriesDiffer, "missing", "paper_form", "v.entries_differ"),
        Impossible("temperature", "temperature_c", 25, 45),
        Impossible("respiratory_rate", "respiratory_rate", 0, 100),
        Impossible("spo2", "spo2", 0, 100),
        Impossible("heart_rate", "heart_rate", 0, 300),
        Impossible("systolic_bp", "systolic_bp", 0, 300),
        new("triage_before_arrival", "impossible", "triaged_at", "v.triaged_at < v.arrived_at", Minutes("v.arrived_at - v.triaged_at")),
        new("late_entry", "late", "received_at", $"v.source = 'app' and v.received_at - v.triaged_at > interval '{LateMinutes} minutes'", Minutes("v.received_at - v.triaged_at")),
        new("duplicate_registration", "duplicate", "arrived_at", $"""
            exists (select 1 from analytics.research_visit e
                     where e.person_id = v.person_id and e.site_id = v.site_id and (e.arrived_at, e.research_id) < (v.arrived_at, v.research_id)
                       and e.arrived_at >= v.arrived_at - interval '{DuplicateMinutes} minutes')
            """),
    ];

    public static Check? Find(string? code) => All.FirstOrDefault(c => c.Code == code);

    private static Check MissingVital(string column) => new($"{column}_missing", "missing", column, $"{Triaged} and v.{column} is null");

    private static Check Impossible(string name, string column, int low, int high) =>
        new($"{name}_impossible", "impossible", column, $"v.{column} not between {low} and {high}", $"v.{column}::text");

    private static string Minutes(string interval) => $"round(extract(epoch from {interval}) / 60)::text || ' min'";
}
