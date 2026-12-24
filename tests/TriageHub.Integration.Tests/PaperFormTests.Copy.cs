using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TriageHub.Integration.Tests;

/// <summary>The paper forms in the reporting copy (ADR 0033, ADR 0045): the same row as an app visit, and nothing that the paper does not say.</summary>
public sealed partial class PaperFormTests
{
    private const string Queries = "/api/v1/research/queries";
    private const string SiteQueries = "/api/v1/research/site-queries";

    /// <summary>What must differ: ids, the way of entry, and what a form cannot say.</summary>
    private const string OnlyHow = "array['research_id', 'person_id', 'source', 'received_at', 'override_reason_missing', 'phone_reason_missing', 'retriage_due', 'retriage_on_time']";

    [Theory]
    [InlineData("green", "green", "fever")]
    [InlineData("yellow", "green", "fever,headache")] // lowered
    [InlineData("incomplete", "yellow", "fever")] // no respiratory rate
    public async Task The_same_visit_gives_the_same_row_from_the_app_and_from_paper(string suggested, string confirmed, string complaints)
    {
        var site = await NewSiteAsync(until: "2026-12-31");
        var desk = await StaffAsync("DEO", site);
        var ticks = complaints.Split(',');
        var rate = suggested == "incomplete" ? (int?)null : 16;
        var arrived = env.Clock.Now;

        // A man: the paper has no box for "not pregnant", so a calm form of a woman of 42 is incomplete by the rules.
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(newPatient: new { name = "Test Same Row", sex = "male", ageEstimateYears = 42, phone = "00000 91234", address = "Synthetic Lane" }), activity: true);
        var visit = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();
        env.Clock.Now += TimeSpan.FromMinutes(2);
        var examined = env.Clock.Now;
        var triaged = await TriageTests.PostAsync(await StaffAsync("Nurse", site), $"/api/v1/arrivals/{visit}/triages", TriageTests.Triage(examined, suggested, confirmed, TriageTests.Inputs(i =>
        {
            i["ageMonths"] = 42 * 12;
            i["sex"] = "male";
            i["respiratoryRate"] = rate;
            i["complaints"] = new JsonArray([.. ticks.Select(t => JsonValue.Create(t))]);
        })));
        Assert.Equal(HttpStatusCode.Created, triaged.StatusCode);
        env.Clock.Now += TimeSpan.FromMinutes(2);
        var seen = env.Clock.Now;
        var doctor = await StaffAsync("Doctor", site);
        Assert.Equal(HttpStatusCode.NoContent, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{visit}/seen", new { })).StatusCode);
        env.Clock.Now += TimeSpan.FromMinutes(2);
        var left = env.Clock.Now;
        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{visit}/disposition", new { kind = "discharged" })).StatusCode);

        await AddAsync(await StaffAsync("DEO", site), "1", new JsonObject
        {
            ["day"] = "2026-10-25",
            ["arrivedAt"] = arrived,
            ["examinedAt"] = examined,
            ["ageMonths"] = (42 * 12) + 11, // 42 years and 11 months is still 42 years
            ["sex"] = "male",
            ["modeOfArrival"] = "walk_in",
            ["respiratoryRate"] = rate,
            ["spo2"] = 98,
            ["heartRate"] = 80,
            ["systolicBp"] = 120,
            ["diastolicBp"] = 80,
            ["avpu"] = "alert",
            ["gcs"] = 15,
            ["temperatureC"] = 38.4,
            ["ticked"] = new JsonArray([.. ticks.Append("patent_airway").Select(t => JsonValue.Create(t))]),
            ["zone"] = confirmed,
            ["firstDoctorAt"] = seen,
            ["disposition"] = "discharged",
            ["dispositionAt"] = left,
        });
        await RefreshAsync();

        Task<string> RowAsync(string source) => env.ScalarAsync($"select (to_jsonb(v) - {OnlyHow})::text from analytics.research_visit v where site_id = '{site}' and source = '{source}'");
        var fromPaper = await RowAsync("paper");
        Assert.Contains($"\"zone\": \"{confirmed}\"", fromPaper);
        Assert.Contains($"\"suggested_zone\": \"{suggested}\"", fromPaper);
        Assert.Equal(await RowAsync("app"), fromPaper);
        // A lowering without a reason is a fault in the app. The paper has no place for a reason: not known, and never found by the check.
        Assert.Equal($"{(suggested == "yellow" ? "true" : "false")}|paper unknown", await env.ScalarAsync($"""
            select string_agg(case source when 'app' then override_reason_missing::text
                                          else case when override_reason_missing is null and phone_reason_missing is null and retriage_due is null and retriage_on_time is null then 'paper unknown' end end, '|' order by source)
              from analytics.research_visit where site_id = '{site}'
            """));
    }

    [Fact]
    public async Task A_form_outside_the_paper_period_and_one_without_a_triage_are_not_counted_as_triaged_paper()
    {
        var (site, desk) = await SiteWithDeskAsync();
        await AddAsync(desk, "1", new JsonObject { ["day"] = "2026-09-20", ["zone"] = "green" });
        await AddAsync(desk, "2", new JsonObject { ["day"] = "2026-08-03", ["disposition"] = "brought_dead", ["nameBlank"] = true });
        Assert.Equal("2", await CopyAsync(site, "count(*)"));

        await SwitchAsync(site, "2026-09-10", "pending");
        await ApproveAsync(site);
        Assert.Equal("1", await CopyAsync(site, "count(*)"));
        Assert.Equal("0|true|true|unknown", await CopyAsync(site, "min(concat_ws('|', triage_count, brought_dead, unknown_patient, case when coalesce(received_at, triaged_at, arrived_at) is null and suggested_zone is null then 'unknown' end))"));
    }

    [Fact]
    public async Task Each_form_is_a_person_of_its_own_and_the_row_holds_nothing_that_leads_to_the_paper_or_the_clerk()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var one = await AddAsync(desk, "SECRET-1", Form());
        var two = await AddAsync(desk, "SECRET-2", Form(f => f["spo2"] = 97));
        Assert.Equal("2|2", await CopyAsync(site, "count(distinct person_id) || '|' || count(distinct research_id)"));
        var rows = await CopyAsync(site, "string_agg(v::text, ' ')");
        var clerk = await env.ScalarAsync($"select entered_by from paper.entry where form_id = '{one}'");
        Assert.All(["SECRET", one.ToString(), two.ToString(), clerk], secret => Assert.DoesNotContain(secret, rows, StringComparison.OrdinalIgnoreCase));
        var ids = await CopyAsync(site, "string_agg(research_id::text || person_id, ',' order by research_id)");
        Assert.Equal(ids, await CopyAsync(site, "string_agg(research_id::text || person_id, ',' order by research_id)")); // the same after another refresh
    }

    [Fact]
    public async Task A_blank_time_is_asked_about_and_the_answer_stays_in_the_copy()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var other = await StaffAsync("HospitalManager", site);
        var form = Form(f => { f.Remove("arrivedAt"); f.Remove("examinedAt"); });
        var id = await AddAsync(desk, "B-7", form);
        await RefreshAsync();
        var analyst = await env.CentralAsync("Analyst");
        var record = Guid.Parse(await env.ScalarAsync($"select research_id from analytics.research_visit where site_id = '{site}'"));

        // Asking now would show the first entry to the person who keys the second one.
        Assert.Equal("second_entry_waiting", await Browser.CodeAsync(await AskAsync(analyst, record, "arrival_time_missing")));
        Assert.Equal(HttpStatusCode.OK, (await SecondAsync(other, id, form.DeepClone().AsObject())).StatusCode);

        foreach (var (check, wrong, value) in new[] { ("arrival_time_missing", "2025-08-03T09:50:00+05:30", "2026-08-03T09:50:00+05:30"), ("triage_time_missing", "2026-08-05T00:00:00+05:30", "2026-08-03T10:05:00+05:30") })
        {
            var finding = Assert.Single(await FindingsAsync(analyst, check, site));
            var known = check == "triage_time_missing" ? JsonValueKind.String : JsonValueKind.Null; // the arrival was answered first
            Assert.Equal(("2026-08-03", known), (finding.GetProperty("day").GetString(), finding.GetProperty("arrivedAt").ValueKind));
            var query = (await Browser.JsonAsync(await AskAsync(analyst, record, check))).GetProperty("id").GetGuid();
            var asked = (await Browser.JsonAsync(await desk.GetAsync(SiteQueries))).GetProperty("queries").EnumerateArray().Single(q => q.GetProperty("query").GetProperty("id").GetGuid() == query);
            Assert.Equal(("B-7", "2026-08-03", JsonValueKind.Null),
                (asked.GetProperty("formNo").GetString(), asked.GetProperty("day").GetString(), asked.GetProperty("token").ValueKind));
            Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsync($"{SiteQueries}/{query}/answer", new { answer = "corrected", value = wrong })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await desk.PostAsync($"{SiteQueries}/{query}/answer", new { answer = "corrected", value })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await analyst.PostAsync($"{Queries}/{query}/close")).StatusCode);
            Assert.Empty(await FindingsAsync(analyst, check, site));
        }

        Assert.Equal("15", await CopyAsync(site, "extract(epoch from min(triaged_at - arrived_at))::int / 60"));
    }

    [Fact]
    public async Task Two_entries_that_differ_are_found_until_the_form_is_settled_and_an_answer_alone_does_not_end_it()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var other = await StaffAsync("HospitalManager", site);
        var id = await AddAsync(desk, "1", Form(f => { f["spo2"] = 98; f["heartRate"] = 900; }));
        await SecondAsync(other, id, Form(f => f["spo2"] = 89));
        var analyst = await env.CentralAsync("Analyst");
        Assert.Equal("98|true", await CopyAsync(site, "min(spo2) || '|' || bool_or(entries_differ)"));
        var record = Assert.Single(await FindingsAsync(analyst, "paper_entries_differ", site)).GetProperty("researchId").GetGuid();

        // An answer about the first entry would override the settled one later.
        Assert.Equal("entries_differ", await Browser.CodeAsync(await AskAsync(analyst, record, "heart_rate_impossible")));
        var query = (await Browser.JsonAsync(await AskAsync(analyst, record, "paper_entries_differ"))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsync($"{SiteQueries}/{query}/answer", new { answer = "not_available" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync($"{SiteQueries}/{query}/answer", new { answer = "confirmed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await analyst.PostAsync($"{Queries}/{query}/close")).StatusCode);
        await RefreshAsync();
        Assert.Single(await FindingsAsync(analyst, "paper_entries_differ", site));

        Assert.Equal(HttpStatusCode.OK, (await SettleAsync(other, id, Form(f => f["spo2"] = 89), "misread")).StatusCode);
        Assert.Equal("89|false", await CopyAsync(site, "min(spo2) || '|' || bool_or(entries_differ)"));
        Assert.Empty(await FindingsAsync(analyst, "paper_entries_differ", site));
    }

    [Fact]
    public async Task A_paper_form_is_never_late_and_a_lowered_zone_on_paper_is_no_missing_reason()
    {
        var (site, desk) = await SiteWithDeskAsync();
        await AddAsync(desk, "1", Form(f => f["zone"] = "green"));
        Assert.Equal("yellow|green", await CopyAsync(site, "min(suggested_zone || '|' || zone)"));
        var analyst = await env.CentralAsync("Analyst");
        foreach (var check in new[] { "late_entry", "override_reason_missing", "phone_reason_missing", "duplicate_registration" })
        {
            Assert.Empty(await FindingsAsync(analyst, check, site));
        }
    }

    private Task ApproveAsync(Guid site) => Sql.ExecuteAsync(env.Database.Superuser, $"""
        update trial.schedule_change set status = 'approved', decided_by = '{Guid.CreateVersion7()}', decided_by_name = 'Test PI', decided_at = now() where site_id = '{site}'
        """);

    /// <summary>A value of the site's rows after a new refresh.</summary>
    private async Task<string> CopyAsync(Guid site, string columns)
    {
        await RefreshAsync();
        return await env.ScalarAsync($"select {columns} from analytics.research_visit v where site_id = '{site}'");
    }

    private async Task RefreshAsync()
    {
        var response = await (await env.CentralAsync("Analyst")).PostAsync("/api/v1/research/copy/refresh");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> AskAsync(Browser analyst, Guid researchId, string check) =>
        analyst.PostAsync(Queries, new { researchId, check, question = "Please look at the paper form." });

    private static async Task<List<JsonElement>> FindingsAsync(Browser analyst, string check, Guid site) =>
        [.. (await Browser.JsonAsync(await analyst.GetAsync($"/api/v1/research/quality/findings?check={check}&siteId={site}"))).GetProperty("findings").EnumerateArray()];
}
