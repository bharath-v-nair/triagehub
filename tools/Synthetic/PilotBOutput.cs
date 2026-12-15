using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Synthetic;

/// <summary>
/// Writes simulated pilot B (ADR 0030) into a database as the system role, or as files: the pilot's nurses, the Trial
/// module's schedule (control wk 5-8, TriageHub wk 9-13) with a daily rollup per day, then the arrivals in batches.
/// Rows keep their generated ids, so a second run adds nothing.
/// </summary>
public static class PilotBOutput
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    public static async Task<IReadOnlyList<PilotWeek>> LoadAsync(Parameters parameters, ulong seed, string connectionString)
    {
        var data = new PilotB(parameters, seed).Generate();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        foreach (var sql in Sql(parameters, data))
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        return Weeks(parameters, data);
    }

    /// <summary><c>data.sql</c>, <c>incidents.json</c> and <c>weekly.json</c> (the measures of each week and of the paper weeks).</summary>
    public static IReadOnlyList<PilotWeek> Write(Parameters parameters, ulong seed, string directory)
    {
        var data = new PilotB(parameters, seed).Generate();
        Directory.CreateDirectory(directory);
        using (var file = new StreamWriter(Path.Combine(directory, "data.sql"), false, new UTF8Encoding(false)) { NewLine = "\n" })
        {
            file.Write($"-- Simulated pilot B (ADR 0030), seed {seed}. Run as triagehub_system into its own database; safe to re-run.\n");
            foreach (var sql in Sql(parameters, data))
            {
                file.Write(sql);
            }
        }

        var weeks = Weeks(parameters, data);
        File.WriteAllText(Path.Combine(directory, "incidents.json"), JsonSerializer.Serialize(new { label = "simulated pilot", seed, data.Incidents }, Json) + "\n");
        File.WriteAllText(Path.Combine(directory, "weekly.json"), JsonSerializer.Serialize(new { label = "simulated pilot", seed, weeks }, Json) + "\n");
        File.WriteAllText(
            Path.Combine(directory, "protocol.json"),
            JsonSerializer.Serialize(new { label = "simulated pilot", seed, weeks = ProtocolLedger.Weeks(data.Protocol) }, Json) + "\n");
        return weeks;
    }

    /// <summary>Weeks 1-13 one by one, then the paper weeks 5-8 together.</summary>
    public static IReadOnlyList<PilotWeek> Weeks(Parameters parameters, PilotBData data) =>
        [.. Enumerable.Range(1, 13).Select(w => PilotWeekly.Measure(data.Arrivals, data.Incidents, parameters, w, w)),
            PilotWeekly.Measure(data.Arrivals, data.Incidents, parameters, 5, 8)];

    public static IEnumerable<string> Sql(Parameters parameters, PilotBData data)
    {
        yield return Doctors.StaffSql();
        yield return NursesSql();
        yield return History.Sql(Schedule, Rollups(data));
        foreach (var batch in data.Arrivals.Chunk(200))
        {
            var sql = new StringBuilder(SqlWriter.Begin);
            foreach (var a in batch)
            {
                SqlWriter.Load(sql, a, events: false, a.Disposition?.At ?? a.ArrivedAt);
            }

            yield return sql.Append(SqlWriter.Commit).ToString();
        }

        yield return ProtocolLedger.Sql(data.Protocol);
        yield return AnalyticsSql(data);
    }

    /// <summary>The pilot's dates and incidents for the data assistant's views (ADR 0032), as the engineer records them.</summary>
    public static string AnalyticsSql(PilotBData data)
    {
        var site = Ids.Site(PilotB.Site);
        var sql = new StringBuilder(SqlWriter.Begin).Append(CultureInfo.InvariantCulture, $"""
            insert into analytics.pilot (site_id, starts_on, ends_on)
            values ('{site}', date '{PilotB.Start:yyyy-MM-dd}', date '{PilotB.Start.AddDays(88):yyyy-MM-dd}')
            on conflict (site_id) do nothing;

            """);
        foreach (var i in data.Incidents)
        {
            sql.Append(CultureInfo.InvariantCulture, $"""
                insert into analytics.pilot_incident (site_id, kind, started_at, ended_at, summary)
                values ('{site}', '{i.Kind}', timestamptz '{i.From:O}', timestamptz '{i.To:O}', '{i.Detail.Replace("'", "''", StringComparison.Ordinal)}')
                on conflict do nothing;

                """);
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }

    /// <summary>The Trial module's periods at S01: paper (control) weeks 5-8, the app (TriageHub) weeks 9-13.</summary>
    public static IReadOnlyList<SchedulePeriod> Schedule =>
    [
        new(PilotB.Site, 0, "control", PilotB.Start.AddDays(28), PilotB.Start.AddDays(55)),
        new(PilotB.Site, 1, "triagehub", PilotB.Start.AddDays(56), PilotB.Start.AddDays(88)),
    ];

    /// <summary>A rollup per day of the schedule, counted from the rows (as the nightly job would).</summary>
    public static IEnumerable<DaySummary> Rollups(PilotBData data) =>
        from a in data.Arrivals
        where !a.Flags.Contains(PilotB.DuplicateFlag) && PilotB.Week(a.TokenDay) >= 5
        group a by a.TokenDay into day
        orderby day.Key
        let triages = day.Select(a => a.Triage).OfType<SyntheticTriage>().ToArray()
        let timed = day.Where(a => a.Triage is { } t && !t.Flags.Contains(PilotB.LateFlag) && !t.Flags.Contains(PilotB.TimeMissingFlag)).ToArray()
        select new DaySummary(PilotB.Site, day.Key, PilotB.Week(day.Key) <= 8 ? "control" : "triagehub", day.Count(), triages.Length,
            triages.Count(PilotWeekly.Complete), 0, 0, Histogram(timed.Select(a => (a.Triage!.ClinicalAt - a.ArrivedAt).TotalMinutes)));

    private static int[] Histogram(IEnumerable<double> minutes)
    {
        var buckets = new int[MinuteHistogram.Buckets];
        foreach (var m in minutes)
        {
            buckets[MinuteHistogram.Bucket(m)]++;
        }

        return buckets;
    }

    /// <summary>The pilot's ten triage nurses at S01, with a Nurse role. No password, PIN or token: nobody signs in as them.</summary>
    private static string NursesSql()
    {
        var sql = new StringBuilder(SqlWriter.Begin);
        for (var k = 1; k <= PilotB.Nurses; k++)
        {
            sql.Append(CultureInfo.InvariantCulture, $"""
                insert into identity.staff (id, user_name, display_name, is_active)
                values ('{PilotB.Nurse(k)}', 'syn.pilot.nurse.{k:00}', 'Pilot nurse {k:00} (syn)', true)
                on conflict (id) do nothing;
                insert into identity.staff_role (id, staff_id, role, site_id, valid_from)
                values ('01930000-0009-7000-8000-{k:000000000000}', '{PilotB.Nurse(k)}', 'Nurse', '{Ids.Site(PilotB.Site)}', timestamptz '2026-07-01 00:00+05:30')
                on conflict (id) do nothing;

                """);
        }

        return sql.Append(SqlWriter.Commit).ToString();
    }
}
