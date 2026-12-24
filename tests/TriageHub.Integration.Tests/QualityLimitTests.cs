namespace TriageHub.Integration.Tests;

/// <summary>
/// The limits of every data quality check, on hand-written rows of the reporting copy: the value just inside is not found, the
/// value just outside is. The generated data plants no example for five checks and none near a limit (<see cref="QualityTests"/>).
/// </summary>
public sealed class QualityLimitTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Clean = "timestamptz '2026-08-03 10:00+05:30'";

    [Fact]
    public async Task Each_check_finds_the_value_just_outside_its_limit_and_not_the_one_just_inside()
    {
        (string Check, string Column, string Inside, string Outside)[] cases =
        [
            ("temperature_missing", "temperature_c", "37", "null"),
            ("respiratory_rate_missing", "respiratory_rate", "18", "null"),
            ("spo2_missing", "spo2", "98", "null"),
            ("heart_rate_missing", "heart_rate", "80", "null"),
            ("systolic_bp_missing", "systolic_bp", "120", "null"),
            ("phone_reason_missing", "phone_reason_missing", "false", "true"),
            ("override_reason_missing", "override_reason_missing", "false", "true"),
            ("paper_entries_differ", "entries_differ", "false", "true"),
            ("temperature_impossible", "temperature_c", "25", "24.9"),
            ("temperature_impossible", "temperature_c", "45", "45.1"),
            ("respiratory_rate_impossible", "respiratory_rate", "0", "-1"),
            ("respiratory_rate_impossible", "respiratory_rate", "100", "101"),
            ("spo2_impossible", "spo2", "0", "-1"),
            ("spo2_impossible", "spo2", "100", "101"),
            ("heart_rate_impossible", "heart_rate", "0", "-1"),
            ("heart_rate_impossible", "heart_rate", "300", "301"),
            ("systolic_bp_impossible", "systolic_bp", "0", "-1"),
            ("systolic_bp_impossible", "systolic_bp", "300", "301"),
            ("triage_before_arrival", "triaged_at", Clean, $"{Clean} - interval '1 second'"),
            ("late_entry", "received_at", $"{Clean} + interval '60 minutes'", $"{Clean} + interval '60 minutes 1 second'"),
        ];
        var expected = new Dictionary<string, List<Guid>>();
        foreach (var (check, column, inside, outside) in cases)
        {
            await AddAsync(Guid.NewGuid(), (column, inside));
            expected.TryAdd(check, []);
            expected[check].Add(await AddAsync(Guid.NewGuid(), (column, outside)));
        }

        // Not a gap: not triaged at all, or a temperature marked as not measured.
        await AddAsync(Guid.NewGuid(), ("triaged_at", "null"), ("received_at", "null"), ("spo2", "null"), ("temperature_c", "null"));
        await AddAsync(Guid.NewGuid(), ("temperature_c", "null"), ("temperature_not_measured", "true"));

        // Only a paper form can leave a time blank. One that shows no triage has no triage time to miss.
        (string, string)[] paper = [("source", "'paper'"), ("override_reason_missing", "null"), ("phone_reason_missing", "null")];
        expected["arrival_time_missing"] = [await AddAsync(Guid.NewGuid(), [.. paper, ("arrived_at", "null")])];
        expected["triage_time_missing"] = [await AddAsync(Guid.NewGuid(), [.. paper, ("triaged_at", "null")])];
        var blank = await AddAsync(Guid.NewGuid(), [.. paper, ("triaged_at", "null"), ("spo2", "null"), ("resolved_checks", "array['triage_before_arrival']")]);
        expected["spo2_missing"].Add(blank); // the time was wrong and is gone; the triage still counts
        await AddAsync(Guid.NewGuid(), [.. paper, ("triaged_at", "null"), ("received_at", "null"), ("triage_count", "0"), ("spo2", "null")]);
        await AddAsync(Guid.NewGuid(), [.. paper, ("received_at", $"{Clean} + interval '9 days'")]);

        // The same person: 30 minutes later is one visit entered twice; a second more, or another site, is a new visit.
        var (twice, back, elsewhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await AddAsync(twice);
        expected["duplicate_registration"] = [await AddAsync(twice, At("30 minutes"))];
        await AddAsync(back);
        await AddAsync(back, At("30 minutes 1 second"));
        await AddAsync(elsewhere);
        await AddAsync(elsewhere, [.. At("5 minutes"), ("site_id", $"'{SessionEnvironment.Site2}'::uuid")]);

        var analyst = await env.CentralAsync("Analyst");
        var checks = (await Browser.JsonAsync(await analyst.GetAsync("/api/v1/research/quality"))).GetProperty("checks").EnumerateArray()
            .Select(c => c.GetProperty("code").GetString()!).ToList();
        Assert.Equal(checks.Order(), expected.Keys.Order());
        foreach (var check in checks)
        {
            var body = await Browser.JsonAsync(await analyst.GetAsync($"/api/v1/research/quality/findings?check={check}"));
            var found = body.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("researchId").GetGuid());
            Assert.True(expected[check].Order().SequenceEqual(found.Order()), $"{check}: found other records than expected");
        }
    }

    private static (string, string)[] At(string later) =>
        [("arrived_at", $"{Clean} + interval '{later}'"), ("triaged_at", $"{Clean} + interval '{later}'"), ("received_at", $"{Clean} + interval '{later}'")];

    /// <summary>One row with nothing wrong, except the columns given.</summary>
    private async Task<Guid> AddAsync(Guid person, params (string Column, string Sql)[] changed)
    {
        var id = Guid.NewGuid();
        var row = new Dictionary<string, string>
        {
            ["research_id"] = $"'{id}'",
            ["person_id"] = $"'{person}'",
            ["site_id"] = $"'{SessionEnvironment.Site1}'",
            ["day"] = "'2026-08-03'",
            ["week_start"] = "'2026-08-03'",
            ["arrived_at"] = Clean,
            ["triaged_at"] = Clean,
            ["received_at"] = Clean,
            ["brought_dead"] = "false",
            ["unknown_patient"] = "false",
            ["phone_reason_missing"] = "false",
            ["override_reason_missing"] = "false",
            ["temperature_not_measured"] = "false",
            ["triage_count"] = "1",
            ["respiratory_rate"] = "18",
            ["spo2"] = "98",
            ["heart_rate"] = "80",
            ["systolic_bp"] = "120",
            ["temperature_c"] = "37",
        };
        foreach (var (column, sql) in changed)
        {
            row[column] = sql;
        }

        await Sql.ExecuteAsync(env.Database.Superuser, $"insert into analytics.research_visit ({string.Join(", ", row.Keys)}) values ({string.Join(", ", row.Values)})");
        return id;
    }
}
