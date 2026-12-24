using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using TriageHub.Modules.Research.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Data freezes (ADR 0033 §9) over the real API: the files add up, match their hashes, name no patient, and stay the same when the
/// study data changes. Nobody can change a frozen row, the database owner included.
/// </summary>
public sealed class FreezeTests(QualityTests.Environment env) : IClassFixture<QualityTests.Environment>
{
    private const string Freezes = "/api/v1/research/freezes";
    private const string LastDay = "2026-10-20";

    [Fact]
    public async Task A_freeze_holds_every_visit_up_to_its_last_day_and_its_files_match_their_hashes()
    {
        var (id, number) = await FreezeAsync("Interim look");
        var freeze = Assert.Single((await ListAsync()), f => f.GetProperty("number").GetInt32() == number);
        var expected = int.Parse(await env.Session.ScalarAsync($"select count(*) from analytics.research_visit where day <= '{LastDay}'"));
        Assert.Equal(expected, freeze.GetProperty("visits").GetInt32());

        var files = freeze.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(["visits.csv", "data-queries.csv", "data-dictionary.csv", "README.txt", "manifest.json"], files.Select(f => f.GetProperty("name").GetString()!));
        var manifest = JsonDocument.Parse(await DownloadAsync(id, "manifest.json")).RootElement;
        foreach (var file in files)
        {
            var bytes = await DownloadAsync(id, file.GetProperty("name").GetString()!);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Assert.Equal(file.GetProperty("sha256").GetString(), hash);
            Assert.Equal(file.GetProperty("bytes").GetInt32(), bytes.Length);
            if (file.GetProperty("name").GetString() is not "manifest.json")
            {
                Assert.Contains(manifest.GetProperty("files").EnumerateArray(), f => f.GetProperty("sha256").GetString() == hash);
            }
        }

        var visits = await RowsAsync(id, "visits.csv");
        Assert.Equal(expected, visits.Count);
        Assert.Equal(expected, visits.Select(v => v["research_id"]).Distinct().Count());
        Assert.Equal(7, visits.Select(v => v["site"]).Distinct().Count());
        Assert.All(visits, v => Assert.True(string.CompareOrdinal(v["day"], LastDay) <= 0));
        var readme = Encoding.UTF8.GetString(await DownloadAsync(id, "README.txt"));
        Assert.Contains($"Visits: {expected} of ", readme, StringComparison.Ordinal);
        Assert.Contains("Generated demo data", readme, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_group_of_fewer_than_five_people_keeps_its_age_band_and_no_file_names_a_patient()
    {
        // The generated data has no group this small: three people become one.
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"""
            update analytics.research_visit set sex = 'other', age_band = '90+' where person_id in
              (select person_id from analytics.research_visit where day <= '{LastDay}' group by person_id order by person_id limit 3)
            """);
        var (id, _) = await FreezeAsync("Privacy");
        var visits = await RowsAsync(id, "visits.csv");
        var groups = visits.Where(v => v["age_band"] != "").GroupBy(v => (v["sex"], v["age_band"])).ToList();
        Assert.NotEmpty(groups);
        Assert.All(groups, g => Assert.True(g.Select(v => v["person_id"]).Distinct().Count() >= 5, $"{g.Key}"));

        // The number in the README is the number of bands taken away.
        var known = int.Parse(await env.Session.ScalarAsync($"select count(age_band) from analytics.research_visit where day <= '{LastDay}'"));
        var hidden = known - visits.Count(v => v["age_band"] != "");
        Assert.True(hidden > 0, "No small group in the data: the test proves nothing");
        Assert.Contains($"{hidden} visits have their age band left out", Encoding.UTF8.GetString(await DownloadAsync(id, "README.txt")), StringComparison.Ordinal);

        var all = new StringBuilder();
        foreach (var name in new[] { "visits.csv", "data-queries.csv", "README.txt" })
        {
            all.Append(Encoding.UTF8.GetString(await DownloadAsync(id, name)));
        }

        var text = all.ToString();
        foreach (var patient in env.Loaded.Select(a => a.Patient).DistinctBy(p => p.Id).Take(300))
        {
            Assert.DoesNotContain(patient.Id.ToString(), text, StringComparison.Ordinal);
            if (patient.Name is { } name)
            {
                Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
            }

            if (patient.Uhid is { } uhid)
            {
                Assert.DoesNotContain(uhid, text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task A_later_change_of_the_study_data_does_not_reach_a_freeze_and_nobody_can_change_one()
    {
        var (id, number) = await FreezeAsync("Locked");
        var before = await DownloadAsync(id, "visits.csv");
        await Sql.ExecuteAsync(env.Session.Database.Superuser, "update analytics.research_visit set heart_rate = 77 where day = '2026-08-03'");
        Assert.Equal(before, await DownloadAsync(id, "visits.csv"));

        foreach (var sql in new[]
        {
            $"update research.freeze set label = 'x' where id = '{id}'", $"delete from research.freeze where id = '{id}'", "truncate research.freeze cascade",
            $"update research.freeze_file set content = '' where freeze_id = '{id}'", $"delete from research.freeze_file where freeze_id = '{id}'", "delete from research.download",
        })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Session.Database.Superuser, sql));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, refused.SqlState);
        }

        var (second, next) = await FreezeAsync("Corrected", id);
        Assert.Equal(number, (await ListAsync()).Single(f => f.GetProperty("number").GetInt32() == next).GetProperty("replaces").GetInt32());
        Assert.NotEqual(before, await DownloadAsync(second, "visits.csv"));
        Assert.Contains($"Replaces freeze {number}.", Encoding.UTF8.GetString(await DownloadAsync(second, "README.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_no_longer_matches_its_hash_is_not_given_out()
    {
        var (id, _) = await FreezeAsync("Damaged");
        // Only someone who first removes the lock can do this.
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"""
            alter table research.freeze_file disable trigger locked;
            update research.freeze_file set content = (select content from research.freeze_file where freeze_id = '{id}' and name = 'README.txt')
             where freeze_id = '{id}' and name = 'visits.csv';
            alter table research.freeze_file enable trigger locked;
            """);
        var response = await env.Analyst.GetAsync($"{Freezes}/{id}/files/visits.csv");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("file_changed", (await Browser.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Each_download_is_logged_with_the_person_the_file_and_the_freeze()
    {
        var (id, number) = await FreezeAsync("Hand over");
        var biostatistician = await env.Session.CentralAsync("Biostatistician");
        Assert.Equal(HttpStatusCode.OK, (await biostatistician.GetAsync($"{Freezes}/{id}/files/visits.csv")).StatusCode);
        var log = (await Browser.JsonAsync(await biostatistician.GetAsync("/api/v1/research/downloads"))).GetProperty("downloads").EnumerateArray();
        var entry = Assert.Single(log, d => d.GetProperty("freeze").GetInt32() == number);
        Assert.Equal(("visits.csv", "Test Biostatistician"), (entry.GetProperty("file").GetString(), entry.GetProperty("person").GetString()));
        Assert.Equal("1", await env.Session.ScalarAsync($"select count(*) from audit.audit_log where action = 'research.freeze.download' and entity_id = '{id}' and actor_id is not null"));
        Assert.Equal(HttpStatusCode.NotFound, (await biostatistician.GetAsync($"{Freezes}/{id}/files/patients.csv")).StatusCode);
    }

    [Theory]
    [InlineData("", LastDay)]
    [InlineData("Line\nbreak", LastDay)]
    [InlineData("Today is not over", "2026-10-25")]
    [InlineData("Before the study", "2026-01-01")]
    [InlineData("No day", null)]
    public async Task A_freeze_needs_a_label_and_a_finished_day_with_visits(string label, string? cutoff) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await env.Analyst.PostAsync(Freezes, new { label, cutoff })).StatusCode);

    [Fact]
    public async Task Only_a_researcher_sees_makes_or_downloads_a_freeze()
    {
        var (id, _) = await FreezeAsync("Closed door");
        var coordinator = await env.Session.CentralAsync("Coordinator");
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync(Freezes)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.PostAsync(Freezes, new { label = "x", cutoff = LastDay })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync($"{Freezes}/{id}/files/visits.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync("/api/v1/research/downloads")).StatusCode);
    }

    [Fact]
    public async Task The_dictionary_covers_every_column_and_every_code_the_database_allows()
    {
        var columns = (await env.Session.ScalarAsync("""
            select string_agg(column_name, ',' order by ordinal_position) from information_schema.columns
             where table_schema = 'analytics' and table_name = 'research_visit'
            """)).Split(',').Select(c => c == "site_id" ? "site" : c);
        Assert.Equal(columns.Order(), Dictionary.Visits.Select(v => v.Name).Order());

        foreach (var (variable, constraint) in new[]
        {
            ("sex", "ck_patient_sex"), ("mode_of_arrival", "ck_arrival_mode"), ("site_mode", "ck_site_mode_period_mode"), ("disposition", "ck_disposition_kind"),
            ("suggested_zone", "ck_triage_suggested_zone"), ("zone", "ck_triage_confirmed_zone"),
        })
        {
            var allowed = (await env.Session.ScalarAsync($"""
                select string_agg(m[1], ', ') from pg_constraint c, regexp_matches(pg_get_constraintdef(c.oid), '''([a-z_]+)''', 'g') m where c.conname = '{constraint}'
                """)).Split(", ");
            Assert.Equal(allowed.Order(), Dictionary.Visits.Single(v => v.Name == variable).Values.Split(", ").Order());
        }
    }

    [Fact]
    public void A_cell_with_a_comma_a_quote_or_a_line_break_stays_one_cell()
    {
        var file = FreezeFile.Table("x.csv", ["a", "b"], [["1,\"2\"", "x\ny"], [null, "z"]]);
        using var text = new StreamReader(FreezeFile.Plain(file.Content));
        Assert.Equal("a,b\r\n\"1,\"\"2\"\"\",\"x\ny\"\r\n,z\r\n", text.ReadToEnd());
        Assert.Equal(2, file.Rows);
    }

    [Fact]
    public void A_person_in_a_small_group_loses_the_age_band_on_every_visit_and_so_do_groups_that_become_small()
    {
        var people = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        // One person turned 90. Without that person 85-89 has only four; 60-64 keeps its five.
        var visits = people[..5].Select(p => (p, (string?)"male", "85-89")).Append((people[0], "male", "90+"))
            .Concat(people[5..10].Select(p => (p, (string?)"male", "60-64")));
        Assert.Equal(people[..5].Order(), SmallGroups.People(visits, 5).Order());
    }

    [Fact]
    public async Task Answers_to_data_queries_reach_the_files_and_later_visits_do_not()
    {
        var closed = await RaiseAsync($"spo2 > 100 and day <= '{LastDay}'", "spo2_impossible");
        var open = await RaiseAsync($"heart_rate is null and triaged_at is not null and day <= '{LastDay}'", "heart_rate_missing");
        var later = await RaiseAsync($"systolic_bp is null and triaged_at is not null and day > '{LastDay}'", "systolic_bp_missing");
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"update research.data_query set status = 'answered', answer = 'corrected', new_value = '96', answered_at = now(), answered_by = raised_by where id = '{closed.Query}'");
        Assert.Equal(HttpStatusCode.NoContent, (await env.Analyst.PostAsync($"/api/v1/research/queries/{closed.Query}/close")).StatusCode);

        var (id, number) = await FreezeAsync("With queries");
        var rows = await RowsAsync(id, "data-queries.csv");
        Assert.DoesNotContain(rows, r => r["query_id"] == later.Query.ToString());
        var (first, second) = (rows.Single(r => r["query_id"] == closed.Query.ToString()), rows.Single(r => r["query_id"] == open.Query.ToString()));
        Assert.Equal(("closed", "96", "1"), (first["status"], first["new_value"], first["applied"]));
        Assert.Equal(("open", "", "0"), (second["status"], second["new_value"], second["applied"]));

        var visit = (await RowsAsync(id, "visits.csv")).Single(v => v["research_id"] == closed.Record.ToString());
        Assert.Equal(("96", "spo2_impossible"), (visit["spo2"], visit["resolved_checks"]));
        var notClosed = rows.Count(r => r["status"] != "closed");
        Assert.Equal(notClosed, (await ListAsync()).Single(f => f.GetProperty("number").GetInt32() == number).GetProperty("openQueries").GetInt32());
        Assert.Contains($"Data queries not closed yet: {notClosed}.", Encoding.UTF8.GetString(await DownloadAsync(id, "README.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_label_is_used_once()
    {
        await FreezeAsync("Final analysis");
        var again = await env.Analyst.PostAsync(Freezes, new { label = "final Analysis", cutoff = LastDay });
        Assert.Equal((HttpStatusCode.Conflict, "label_used"), (again.StatusCode, (await Browser.JsonAsync(again)).GetProperty("code").GetString()));
    }

    /// <summary>The day must be over, in Indian time, when the copy was made.</summary>
    [Theory]
    [InlineData("2026-10-21T18:29:00Z", HttpStatusCode.BadRequest)]
    [InlineData("2026-10-21T18:31:00Z", HttpStatusCode.Created)]
    public async Task The_last_day_ends_at_midnight_in_India(string refreshedAt, HttpStatusCode expected)
    {
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"""
            create table if not exists research.kept_run as select id, started_at from research.refresh_run;
            update research.refresh_run set started_at = '{refreshedAt}';
            """);
        try
        {
            Assert.Equal(expected, (await env.Analyst.PostAsync(Freezes, new { label = $"Midnight {refreshedAt}", cutoff = "2026-10-21" })).StatusCode);
        }
        finally
        {
            await Sql.ExecuteAsync(env.Session.Database.Superuser, """
                update research.refresh_run r set started_at = k.started_at from research.kept_run k where k.id = r.id;
                drop table research.kept_run;
                """);
        }
    }

    private async Task<(Guid Query, Guid Record)> RaiseAsync(string where, string check)
    {
        var record = Guid.Parse(await env.Session.ScalarAsync($"select research_id from analytics.research_visit where {where} order by research_id limit 1"));
        var response = await env.Analyst.PostAsync("/api/v1/research/queries", new { researchId = record, check, question = "Please check the paper record." });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await Browser.JsonAsync(response)).GetProperty("id").GetGuid(), record);
    }

    private async Task<(Guid Id, int Number)> FreezeAsync(string label, Guid? replaces = null)
    {
        var response = await env.Analyst.PostAsync(Freezes, new { label, cutoff = LastDay, replaces });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("number").GetInt32());
    }

    private async Task<List<JsonElement>> ListAsync() =>
        [.. (await Browser.JsonAsync(await env.Analyst.GetAsync(Freezes))).GetProperty("freezes").EnumerateArray()];

    private async Task<byte[]> DownloadAsync(Guid id, string name)
    {
        var response = await env.Analyst.GetAsync($"{Freezes}/{id}/files/{name}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(name, response.Content.Headers.ContentDisposition!.FileName, StringComparison.Ordinal);
        return await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The rows by column name. No cell of these files needs quotes.</summary>
    private async Task<List<Dictionary<string, string>>> RowsAsync(Guid id, string name)
    {
        var lines = Encoding.UTF8.GetString(await DownloadAsync(id, name)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0].Split(',');
        return [.. lines.Skip(1).Select(l => header.Zip(l.Split(',')).ToDictionary(p => p.First, p => p.Second))];
    }
}
