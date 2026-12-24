using System.Net;
using System.Text.Json;
using TriageHub.Modules.Research.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Data queries (ADR 0033) over the real API: the analyst asks, the site answers with a code or a checked value, the analyst
/// closes. The answer reaches the reporting copy and stays there after a rebuild; the clinical record never changes.
/// </summary>
public sealed class DataQueryTests(QualityTests.Environment env) : IClassFixture<QualityTests.Environment>
{
    private const string Queries = "/api/v1/research/queries";
    private const string SiteQueries = "/api/v1/research/site-queries";

    [Fact]
    public async Task A_corrected_value_reaches_the_copy_and_stays_after_a_rebuild_while_the_clinical_record_keeps_its_own()
    {
        var record = await FindAsync("spo2_impossible");
        var clinical = await ClinicalAsync(record.Id);
        var id = await RaiseAsync(record.Id, "spo2_impossible");
        var clerk = await StaffAsync("DEO", record.Site);

        var seen = Assert.Single(await ListAsync(clerk, SiteQueries), q => q.GetProperty("query").GetProperty("id").GetGuid() == id);
        Assert.Equal("open", seen.GetProperty("query").GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(seen.GetProperty("token").GetString()));
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("triagedAt").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(clerk, id, "corrected", "9.7"));

        // A doubtful answer goes back with a new question; the site answers again.
        Assert.Equal(HttpStatusCode.NoContent, (await env.Analyst.PostAsync($"{Queries}/{id}/return", new { question = "Is it 97?" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(clerk, id, "corrected", "97"));
        Assert.Equal(record.Value, await CopyAsync(record.Id, "spo2"));

        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(id));
        Assert.Equal("97", await CopyAsync(record.Id, "spo2"));
        Assert.True((await env.Analyst.PostAsync("/api/v1/research/copy/refresh")).IsSuccessStatusCode);
        Assert.Equal("97", await CopyAsync(record.Id, "spo2"));
        Assert.Equal(clinical, await ClinicalAsync(record.Id));
        Assert.DoesNotContain(await FindingsAsync("spo2_impossible"), f => f.Id == record.Id);

        Assert.Equal("research.query.answer,research.query.answer,research.query.close,research.query.raise,research.query.return",
            await env.Session.ScalarAsync($"select string_agg(action, ',' order by action) from audit.audit_log where entity_id = '{id}' and actor_id is not null"));
        Assert.Equal("Is it 97?", await env.Session.ScalarAsync(
            $"select after->>'question' from audit.audit_log where entity_id = '{id}' and action = 'research.query.return'"));
        Assert.Equal("2", await env.Session.ScalarAsync(
            "select count(distinct site_id is null) from audit.audit_log where action = 'record.view' and entity = 'research.data_query'"));
        Assert.Equal($"{record.Value}>97", await env.Session.ScalarAsync(
            $"select (before->>'value') || '>' || (after->>'value') from audit.audit_log where entity_id = '{id}' and action = 'research.query.answer' and after->>'value' = '97'"));
    }

    [Theory]
    [InlineData("spo2_impossible", "not_available", "spo2 is null")]
    [InlineData("late_entry", "confirmed", "received_at - triaged_at > interval '60 minutes'")]
    [InlineData("phone_reason_missing", "not_available", "phone_reason_missing")]
    [InlineData("duplicate_registration", "duplicate", "duplicate_confirmed")]
    [InlineData("duplicate_registration", "confirmed", "not duplicate_confirmed")]
    public async Task A_closed_answer_settles_the_question_and_opens_no_new_one(string check, string answer, string expected)
    {
        var record = await FindAsync(check);
        var id = await RaiseAsync(record.Id, check);
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(await StaffAsync("DEO", record.Site), id, answer, null));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(id));

        Assert.Equal("True", await env.Session.ScalarAsync($"select {expected} from analytics.research_visit where research_id = '{record.Id}'"));
        foreach (var each in new[] { check, "spo2_missing" })
        {
            Assert.DoesNotContain(await FindingsAsync(each), f => f.Id == record.Id);
        }
    }

    [Fact]
    public async Task A_question_is_asked_once_and_each_step_only_in_its_turn()
    {
        var record = await FindAsync("late_entry");
        var id = await RaiseAsync(record.Id, "late_entry");
        Assert.Equal(HttpStatusCode.Conflict, (await PostQueryAsync(env.Analyst, record.Id, "late_entry", "Again?")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, await CloseAsync(id));

        var clerk = await StaffAsync("DEO", record.Site);
        // The question is about the triage time, so the clerk sees the saved one.
        var asked = Assert.Single(await ListAsync(clerk, SiteQueries), q => q.GetProperty("query").GetProperty("id").GetGuid() == id);
        Assert.Equal(await env.Session.ScalarAsync($"select extract(epoch from triaged_at)::bigint from analytics.research_visit where research_id = '{record.Id}'"),
            asked.GetProperty("triagedAt").GetDateTimeOffset().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.BadRequest, await AnswerAsync(clerk, id, "duplicate", null));
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(clerk, id, "confirmed", null));
        Assert.Equal(HttpStatusCode.Conflict, await AnswerAsync(clerk, id, "confirmed", null));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(id));
        Assert.Equal(HttpStatusCode.Conflict, await CloseAsync(id));
    }

    [Fact]
    public async Task Only_a_record_the_check_finds_can_be_asked_about()
    {
        var late = await FindAsync("late_entry");
        Assert.Equal(HttpStatusCode.NotFound, (await PostQueryAsync(env.Analyst, late.Id, "duplicate_registration", "Same visit?")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostQueryAsync(env.Analyst, Guid.NewGuid(), "late_entry", "Why?")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostQueryAsync(env.Analyst, late.Id, "drop", "Why?")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostQueryAsync(env.Analyst, late.Id, "late_entry", " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostQueryAsync(env.Analyst, late.Id, "late_entry", new string('a', 301))).StatusCode);
    }

    [Fact]
    public async Task A_site_sees_and_answers_its_own_queries_only_and_each_side_keeps_to_its_part()
    {
        var record = await FindAsync("temperature_missing");
        var id = await RaiseAsync(record.Id, "temperature_missing");
        var other = await StaffAsync("HospitalManager", record.Site == SessionEnvironment.Site1 ? SessionEnvironment.Site2 : SessionEnvironment.Site1);
        Assert.DoesNotContain(await ListAsync(other, SiteQueries), q => q.GetProperty("query").GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.NotFound, await AnswerAsync(other, id, "not_available", null));
        Assert.Equal("open", await env.Session.ScalarAsync($"select status from research.data_query where id = '{id}'"));

        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(env.Analyst, id, "not_available", null));
        Assert.Equal(HttpStatusCode.Forbidden, (await env.Analyst.GetAsync(SiteQueries)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await AnswerAsync(await StaffAsync("Nurse", record.Site), id, "not_available", null));
        foreach (var browser in new[] { other, await env.Session.CentralAsync("Coordinator") })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Queries)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PostQueryAsync(browser, record.Id, "temperature_missing", "Why?")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"{Queries}/{id}/close")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync($"{Queries}/{id}/return", new { question = "?" })).StatusCode);
        }
    }

    [Fact]
    public async Task A_corrected_time_that_is_still_before_the_arrival_is_found_again()
    {
        var record = await FindAsync("late_entry");
        var arrived = $"(select arrived_at from analytics.research_visit where research_id = '{record.Id}')";
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"update analytics.research_visit set triaged_at = {arrived} - interval '20 minutes', received_at = {arrived} where research_id = '{record.Id}'");
        var clerk = await StaffAsync("DEO", record.Site);
        foreach (var (minutes, found) in new[] { (-10, true), (5, false) })
        {
            var id = await RaiseAsync(record.Id, "triage_before_arrival");
            var time = await env.Session.ScalarAsync($"select to_char(({arrived} + interval '{minutes} minutes') at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"')");
            Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(clerk, id, "corrected", time));
            Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(id));
            env.Session.Clock.Now += TimeSpan.FromSeconds(1); // The later answer counts.
            Assert.Equal(found, (await FindingsAsync("triage_before_arrival")).Any(f => f.Id == record.Id));
        }

        // The re-triages were counted from the wrong time.
        Assert.Equal("unknown", await env.Session.ScalarAsync(
            $"select case when retriage_due is null and retriage_on_time is null then 'unknown' else 'counted' end from analytics.research_visit where research_id = '{record.Id}'"));
    }

    [Fact]
    public async Task An_answer_no_longer_applies_when_an_earlier_first_triage_arrives_later()
    {
        var record = await FindAsync("spo2_impossible");
        var id = await RaiseAsync(record.Id, "spo2_impossible");
        Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(await StaffAsync("DEO", record.Site), id, "corrected", "91"));
        Assert.Equal(HttpStatusCode.NoContent, await CloseAsync(id));
        Assert.Equal("91", await CopyAsync(record.Id, "spo2"));

        // The offline tablet's triage: a copy of the first one, a minute earlier, with a real low value.
        var columns = await env.Session.ScalarAsync(
            "select string_agg(quote_ident(column_name), ', ') from information_schema.columns where table_schema = 'triage' and table_name = 'triage' and is_generated = 'NEVER'");
        await Sql.ExecuteAsync(env.Session.Database.Superuser, $"""
            insert into triage.triage ({columns}) select {columns} from (select (jsonb_populate_record(t, jsonb_build_object('id', gen_random_uuid(), 'seq', t.seq + 100,
                'clinical_at', t.clinical_at - interval '1 minute', 'inputs', jsonb_set(t.inputs, array['spo2'], '85')))).*
              from triage.triage t where t.id = (select triage_id from research.data_query where id = '{id}')) earlier
            """);
        Assert.True((await env.Analyst.PostAsync("/api/v1/research/copy/refresh")).IsSuccessStatusCode);
        Assert.Equal("85", await CopyAsync(record.Id, "spo2"));
        Assert.Equal("{}", await CopyAsync(record.Id, "resolved_checks"));
    }

    [Theory]
    [InlineData("spo2_missing", "spo2", "corrected", "97", true, "97")]
    [InlineData("spo2_missing", "spo2", "corrected", "101", false, null)]
    [InlineData("spo2_missing", "spo2", "corrected", "-1", false, null)]
    [InlineData("spo2_missing", "spo2", "corrected", "Ravi", false, null)]
    [InlineData("spo2_missing", "spo2", "corrected", null, false, null)]
    [InlineData("spo2_missing", "spo2", "confirmed", null, false, null)]
    [InlineData("spo2_impossible", "spo2", "confirmed", null, false, null)]
    [InlineData("temperature_missing", "temperature_c", "corrected", "37.45", false, null)]
    [InlineData("temperature_missing", "temperature_c", "corrected", "38.4", true, "38.4")]
    [InlineData("phone_reason_missing", "phone_reason", "corrected", "refused", true, "refused")]
    [InlineData("phone_reason_missing", "phone_reason", "corrected", "call his brother", false, null)]
    [InlineData("override_reason_missing", "override_reason", "corrected", "other", false, null)]
    [InlineData("override_reason_missing", "override_reason", "corrected", "wrong_reading", true, "wrong_reading")]
    [InlineData("late_entry", "received_at", "corrected", "2026-10-01T10:05:00+05:30", true, "2026-10-01T04:35:00.0000000+00:00")]
    [InlineData("late_entry", "received_at", "corrected", "2026-10-01T10:05:00", false, null)]
    [InlineData("late_entry", "received_at", "corrected", "2027-10-01T10:05:00+05:30", false, null)]
    [InlineData("duplicate_registration", "arrived_at", "corrected", "2026-10-01T10:05:00+05:30", false, null)]
    [InlineData("duplicate_registration", "arrived_at", "not_available", null, false, null)]
    [InlineData("arrival_time_missing", "arrived_at", "corrected", "2026-10-01T10:05:00+05:30", true, "2026-10-01T04:35:00.0000000+00:00")]
    [InlineData("arrival_time_missing", "arrived_at", "confirmed", null, false, null)]
    [InlineData("paper_entries_differ", "paper_form", "confirmed", null, true, null)]
    [InlineData("paper_entries_differ", "paper_form", "corrected", "97", false, null)]
    [InlineData("paper_entries_differ", "paper_form", "not_available", null, false, null)]
    [InlineData("late_entry", "received_at", "confirmed", "a note", false, null)]
    [InlineData("late_entry", "received_at", "corrected", "2026-10-01T10:05:00.000", false, null)]
    [InlineData("late_entry", "received_at", "confirmed", null, true, null)]
    [InlineData("duplicate_registration", "arrived_at", "duplicate", null, true, null)]
    [InlineData("spo2_missing", "spo2", "not_available", null, true, null)]
    [InlineData("late_entry", "received_at", "drop", null, false, null)]
    public void An_answer_is_a_code_or_a_checked_value_never_text(string check, string field, string answer, string? value, bool accepted, string? stored)
    {
        var result = Answers.Accept(check, field, answer, value, new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal((accepted, stored), (result is not null, result?.NewValue));
    }

    private sealed record Found(Guid Id, Guid Site, string? Value);

    /// <summary>A record this check finds that no query asks about yet: the tests of this class share one database.</summary>
    private async Task<Found> FindAsync(string check)
    {
        var asked = (await ListAsync(env.Analyst, Queries)).Select(q => q.GetProperty("researchId").GetGuid()).ToHashSet();
        return (await FindingsAsync(check)).First(f => !asked.Contains(f.Id));
    }

    private async Task<List<Found>> FindingsAsync(string check) =>
        [.. (await Browser.JsonAsync(await env.Analyst.GetAsync($"/api/v1/research/quality/findings?check={check}"))).GetProperty("findings").EnumerateArray()
            .Select(f => new Found(f.GetProperty("researchId").GetGuid(), f.GetProperty("siteId").GetGuid(), f.GetProperty("value").GetString()))];

    private static async Task<List<JsonElement>> ListAsync(Browser browser, string path)
    {
        var response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await Browser.JsonAsync(response)).GetProperty("queries").EnumerateArray()];
    }

    private static Task<HttpResponseMessage> PostQueryAsync(Browser browser, Guid researchId, string check, string question) =>
        browser.PostAsync(Queries, new { researchId, check, question });

    private async Task<Guid> RaiseAsync(Guid researchId, string check)
    {
        var response = await PostQueryAsync(env.Analyst, researchId, check, "Please check the paper record.");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<HttpStatusCode> AnswerAsync(Browser browser, Guid id, string answer, string? value) =>
        (await browser.PostAsync($"{SiteQueries}/{id}/answer", new { answer, value })).StatusCode;

    private async Task<HttpStatusCode> CloseAsync(Guid id) => (await env.Analyst.PostAsync($"{Queries}/{id}/close")).StatusCode;

    private async Task<Browser> StaffAsync(string role, Guid site)
    {
        var staff = await env.Session.NewStaffAsync(role, site);
        var (browser, _) = await env.Session.DeviceBrowserAsync(site, "laptop");
        var signIn = await browser.SignInAsync(SessionEnvironment.UserName(staff));
        Assert.True(signIn.IsSuccessStatusCode, $"{role}: {signIn.StatusCode}");
        return browser;
    }

    private Task<string> CopyAsync(Guid id, string column) => env.Session.ScalarAsync($"select {column}::text from analytics.research_visit where research_id = '{id}'");

    private Task<string> ClinicalAsync(Guid id) => env.Session.ScalarAsync(
        $"select md5(string_agg(t::text, '|' order by t.id)) from triage.triage t join research.pseudonym p on p.source_id = t.arrival_id where p.research_id = '{id}'");
}
