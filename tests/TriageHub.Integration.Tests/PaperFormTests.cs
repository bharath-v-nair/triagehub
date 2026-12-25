using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>The paper forms of the control period (ADR 0045). Every test has a hospital of its own, on paper from 1 Jul to 30 Sep 2026.</summary>
public sealed partial class PaperFormTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Forms = "/api/v1/paper/forms";
    private const string RuleVersion1 = "01930000-0010-7000-8000-000000000001";

    [Fact]
    public async Task The_written_zone_is_kept_and_the_rules_zone_is_stored_beside_it()
    {
        var (site, desk) = await SiteWithDeskAsync();

        // Yellow on paper; the respiratory rate makes it Red by the rules.
        var id = await AddAsync(desk, "a-1", Form(f => { f["respiratoryRate"] = 32; f["zone"] = "yellow"; }));

        Assert.Equal($"yellow,red,{RuleVersion1}", await env.ScalarAsync(
            $"select concat_ws(',', content ->> 'zone', rule_zone, rule_version_id) from paper.current_form where id = '{id}'"));
        Assert.Equal("A-1", await env.ScalarAsync($"select form_no from paper.form where site_id = '{site}'"));
    }

    [Fact]
    public async Task A_first_entry_that_began_with_a_photo_says_so_and_no_other_entry_can()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var call = await PhotoCallAsync(site);
        var id = (await Browser.JsonAsync(await desk.PostAsync(Forms, new { formNo = "1", values = Form(), otherPatient = false, photoCallId = call }))).GetProperty("id").GetGuid();
        Assert.Equal(call.ToString(), await env.ScalarAsync($"select photo_call_id from paper.entry where form_id = '{id}'"));
        Assert.Equal("ck_entry_photo", (await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into paper.entry (form_id, kind, site_id, day, content, content_hash, entered_by, entered_by_name, entered_at, photo_call_id)
            select form_id, 'second', site_id, day, content, content_hash, entered_by, entered_by_name, entered_at, photo_call_id from paper.entry where form_id = '{id}'
            """))).ConstraintName);
    }

    [Theory]
    [InlineData("invented")]
    [InlineData("another person's")]
    [InlineData("another feature's")]
    [InlineData("without an answer")]
    [InlineData("used for another form")]
    public async Task Only_the_own_and_unused_photo_call_marks_an_entry(string kind)
    {
        var (site, desk) = await SiteWithDeskAsync();
        var call = await PhotoCallAsync(site);
        object Body(string no, int spo2) => new { formNo = no, values = Form(f => f["spo2"] = spo2), otherPatient = false, photoCallId = call };
        switch (kind)
        {
            case "invented":
                call = Guid.CreateVersion7();
                break;
            case "another person's":
                await StaffAsync("DEO", site);
                await Sql.ExecuteAsync(env.Database.Superuser, $"update ai.call set staff_id = (select id from identity.staff where id <> staff_id limit 1) where id = '{call}'");
                break;
            case "another feature's":
                await Sql.ExecuteAsync(env.Database.Superuser, $"update ai.call set feature = 'voice-vitals' where id = '{call}'");
                break;
            case "without an answer":
                await Sql.ExecuteAsync(env.Database.Superuser, $"update ai.call set outcome = 'fallback' where id = '{call}'");
                break;
            default:
                Assert.Equal(HttpStatusCode.Created, (await desk.PostAsync(Forms, Body("1", 97))).StatusCode);
                break;
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsync(Forms, Body("2", 96))).StatusCode);
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from paper.form where site_id = '{site}' and form_no = '2'"));
    }

    [Theory]
    [InlineData("rr_less_than_10_or_greater_than_24_per_min", "red")]
    [InlineData("p_u_score_on_avpu_or_gcs_less_than_12", "red")]
    [InlineData("noisy_breathing_stridor", "red")]
    [InlineData("chest_pain", "red")]
    [InlineData("v_on_avpu_or_gcs_13_or_14", "yellow")]
    [InlineData("headache", "yellow")]
    public async Task A_ticked_box_counts_with_no_number_beside_it_and_no_number_is_made_up(string box, string expected)
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", new JsonObject { ["day"] = "2026-08-03", ["ticked"] = new JsonArray(box), ["zone"] = "green" });
        Assert.Equal(expected, await env.ScalarAsync($"select rule_zone from paper.entry where form_id = '{id}'"));
        Assert.Equal("day,ticked,zone", await KeysAsync(id));
    }

    [Fact]
    public async Task Blank_stays_blank_and_a_name_or_phone_in_the_request_is_not_stored()
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", new JsonObject { ["day"] = "2026-08-03", ["name"] = "Demo Person", ["phone"] = "0000000000", ["spo2"] = null, ["nameBlank"] = false });
        Assert.Equal("day", await KeysAsync(id));
        Assert.Equal("", await env.ScalarAsync($"select rule_zone from paper.entry where form_id = '{id}'")); // no triage on the paper, so no zone
    }

    [Fact]
    public async Task Clinical_times_come_from_the_paper_and_the_time_of_entry_is_apart()
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form());
        Assert.Equal("t", await env.ScalarAsync($"""
            select case when (content ->> 'examinedAt')::timestamptz = '2026-08-03 10:12+05:30' and entered_at = '{env.Clock.GetUtcNow():O}' then 't' end
              from paper.current_form where id = '{id}'
            """));
    }

    [Theory]
    [InlineData("2026-06-30", false)] // before the control period
    [InlineData("2026-07-01", true)]
    [InlineData("2026-09-30", true)]
    [InlineData("2026-10-01", false)] // the day of the switch
    public async Task Only_a_day_of_the_hospitals_paper_period_is_taken(string day, bool taken)
    {
        var (_, desk) = await SiteWithDeskAsync();
        var response = await PostAsync(desk, "1", new JsonObject { ["day"] = day, ["zone"] = "green" });
        Assert.Equal(taken ? null : "not_paper_period", taken ? null : await Browser.CodeAsync(response));
        Assert.Equal(taken ? HttpStatusCode.Created : HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task The_approved_actual_switch_ends_the_paper_period_and_a_pending_one_does_not()
    {
        var (site, desk) = await SiteWithDeskAsync();
        await SwitchAsync(site, "2026-09-10", "pending");
        await AddAsync(desk, "1", new JsonObject { ["day"] = "2026-09-20" });
        await ApproveAsync(site);
        Assert.Equal("not_paper_period", await Browser.CodeAsync(await PostAsync(desk, "2", new JsonObject { ["day"] = "2026-09-10" })));
        await AddAsync(desk, "3", new JsonObject { ["day"] = "2026-09-09" });
        var period = (await Browser.JsonAsync(await desk.GetAsync(Forms))).GetProperty("period");
        Assert.Equal(("2026-07-01", "2026-09-09"), (period.GetProperty("from").GetString(), period.GetProperty("to").GetString()));
    }

    [Fact]
    public async Task A_hospital_with_no_control_period_takes_no_form()
    {
        var site = await NewSiteAsync(control: false);
        Assert.Equal("not_paper_period", await Browser.CodeAsync(await PostAsync(await StaffAsync("DEO", site), "1", Form())));
    }

    [Fact]
    public async Task A_form_is_entered_once_also_under_another_number_unless_it_is_another_patient()
    {
        var (_, desk) = await SiteWithDeskAsync();
        await AddAsync(desk, "7", Form());
        Assert.Equal("already_entered", await Browser.CodeAsync(await PostAsync(desk, " 7 ", Form(f => f["spo2"] = 91))));
        Assert.Equal("already_entered", await Browser.CodeAsync(await PostAsync(desk, "7", Form())));
        Assert.Equal("same_content", await Browser.CodeAsync(await PostAsync(desk, "8", Form())));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(desk, "8", Form(), otherPatient: true)).StatusCode);
    }

    [Theory]
    [InlineData("day", null)]
    [InlineData("examinedAt", "2027-08-03T10:00:00+05:30")]
    [InlineData("day", "2027-08-03")]
    [InlineData("arrivedAt", "2026-11-20T10:00:00+05:30")] // a visit after the switch, under a day before it
    [InlineData("examinedAt", "2026-08-02T10:00:00+05:30")]
    [InlineData("zone", "black")]
    [InlineData("sex", "m")]
    [InlineData("disposition", "home")]
    [InlineData("spo2", -1)]
    [InlineData("ticked", "a_name")]
    public async Task A_value_that_no_form_can_hold_is_refused(string field, object? value)
    {
        var (_, desk) = await SiteWithDeskAsync();
        var response = await PostAsync(desk, "1", Form(f => f[field] = field == "ticked" ? new JsonArray((string)value!) : JsonValue.Create(value)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_form"), (response.StatusCode, await Browser.CodeAsync(response)));
    }

    [Fact]
    public async Task The_first_forms_wait_for_a_blind_second_entry_by_another_person()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form());
        var other = await StaffAsync("DEO", site);

        // Neither the list nor the form shows what the first person keyed.
        var row = (await Browser.JsonAsync(await other.GetAsync($"{Forms}?status=waiting"))).GetProperty("forms")[0];
        Assert.All(["day", "zone", "ruleZone"], name => Assert.Equal(JsonValueKind.Null, row.GetProperty(name).ValueKind));
        // Nor does a used number, or an unused one, tell which form has the same values.
        Assert.Equal("already_entered", await Browser.CodeAsync(await PostAsync(other, "1", Form())));
        Assert.DoesNotContain("Form 1", await (await PostAsync(other, "2", Form())).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("second_entry_waiting", await Browser.CodeAsync(await other.GetAsync($"{Forms}/{id}")));
        Assert.Equal("second_person", await Browser.CodeAsync(await SecondAsync(desk, id, Form())));

        // The same content with the ticks in another order and the time in another zone is the same form.
        var second = await SecondAsync(other, id, Form(f => { f["examinedAt"] = "2026-08-03T04:42:00Z"; f["ticked"] = new JsonArray("patent_airway", "headache", "fever"); }));
        Assert.Equal("matched", (await Browser.JsonAsync(second)).GetProperty("status").GetString());
        Assert.Equal("not_waiting", await Browser.CodeAsync(await SecondAsync(other, id, Form())));
    }

    [Fact]
    public async Task A_difference_is_settled_with_a_reason_by_someone_other_than_the_first_person()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form(f => f["spo2"] = 98));
        var other = await StaffAsync("HospitalManager", site);
        var second = await Browser.JsonAsync(await SecondAsync(other, id, Form(f => f["spo2"] = 89)));
        Assert.Equal(("differs", "spo2"), (second.GetProperty("status").GetString(), second.GetProperty("differs")[0].GetString()));

        // Until then the first entry counts.
        Assert.Equal("98", await env.ScalarAsync($"select content ->> 'spo2' from paper.current_form where id = '{id}'"));
        Assert.Equal("second_person", await Browser.CodeAsync(await SettleAsync(desk, id, Form(f => f["spo2"] = 89), "misread")));
        Assert.Equal("invalid_form", await Browser.CodeAsync(await SettleAsync(other, id, Form(f => f["spo2"] = 89), null)));
        Assert.Equal("invalid_form", await Browser.CodeAsync(await SettleAsync(other, id, Form(f => { f["spo2"] = 89; f["zone"] = "red"; }), "misread")));
        Assert.Equal(HttpStatusCode.OK, (await SettleAsync(other, id, Form(f => f["spo2"] = 89), "misread")).StatusCode);

        Assert.Equal("settled,89,red", await env.ScalarAsync($"select concat_ws(',', status, content ->> 'spo2', rule_zone) from paper.current_form where id = '{id}'"));
        Assert.Equal("not_differing", await Browser.CodeAsync(await SettleAsync(other, id, Form(), "misread")));
        var form = await Browser.JsonAsync(await other.GetAsync($"{Forms}/{id}"));
        Assert.Equal(["first", "second", "settled"], form.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        // The audit log says which fields, never what they hold.
        Assert.Equal("""{"fields": ["spo2"], "reason": "misread"}""", await env.ScalarAsync($"select after::text from audit.audit_log where action = 'paper.settled' and entity_id = '{id}'"));
    }

    [Fact]
    public async Task A_second_reading_with_another_day_is_a_difference_also_when_that_day_is_outside_the_period()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", new JsonObject { ["day"] = "2026-08-03", ["zone"] = "green" });
        var other = await StaffAsync("DEO", site);
        var after = new JsonObject { ["day"] = "2026-10-03", ["zone"] = "green" };
        Assert.Equal("differs", (await Browser.JsonAsync(await SecondAsync(other, id, after))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await SettleAsync(other, id, after, "misread")).StatusCode);
        var row = (await Browser.JsonAsync(await other.GetAsync(Forms))).GetProperty("forms")[0];
        Assert.Equal(("2026-10-03", true), (row.GetProperty("day").GetString(), row.GetProperty("outsidePeriod").GetBoolean()));
    }

    [Fact]
    public async Task Two_second_entries_at_the_same_moment_leave_one()
    {
        var (site, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form());
        var (one, two) = (await StaffAsync("DEO", site), await StaffAsync("DEO", site));
        var replies = await Task.WhenAll(SecondAsync(one, id, Form()), SecondAsync(two, id, Form()));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], replies.Select(r => r.StatusCode).Order());
    }

    [Theory]
    [InlineData(null, "green")]
    [InlineData("respiratoryRate", "incomplete")] // a blank never gives Green
    public async Task A_calm_form_is_green_by_the_rules_and_a_blank_makes_it_incomplete(string? blank, string expected)
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form(f =>
        {
            f["ticked"] = new JsonArray("fever", "patent_airway");
            if (blank is not null)
            {
                f.Remove(blank);
            }
        }));
        Assert.Equal($"{expected},{{{blank}}}", await env.ScalarAsync($"select rule_zone || ',' || rule_missing::text from paper.current_form where id = '{id}'"));
    }

    [Fact]
    public async Task A_hospital_with_no_rule_version_at_that_time_uses_the_first_entrys_version_for_every_entry()
    {
        var (site, desk) = await SiteWithDeskAsync();
        await Sql.ExecuteAsync(env.Database.Superuser, $"update rules.site_rule_rollout set effective_from = '2026-10-01+05:30' where site_id = '{site}'");
        var id = await AddAsync(desk, "1", Form());
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from) values ('{site}', '01930000-0010-7000-8000-000000000002', '2026-10-02+05:30')
            """);
        Assert.Equal(HttpStatusCode.OK, (await SecondAsync(await StaffAsync("DEO", site), id, Form())).StatusCode);
        Assert.Equal($"2,{RuleVersion1}", await env.ScalarAsync($"select count(*) || ',' || min(rule_version_id::text) from paper.entry where form_id = '{id}' group by rule_version_id"));
    }

    [Fact]
    public async Task The_application_role_has_no_right_to_change_an_entry()
    {
        foreach (var table in new[] { "paper.form", "paper.entry", "paper.current_form" })
        {
            Assert.Equal("False", await env.ScalarAsync($"""
                select bool_or(has_table_privilege(r, '{table}', p)) from unnest(array['triagehub_app', 'triagehub_system']) r, unnest(array['update', 'delete', 'truncate']) p
                """));
        }
    }

    [Fact]
    public async Task After_the_first_ten_only_a_sample_waits_for_a_second_entry()
    {
        var (site, desk) = await SiteWithDeskAsync();
        Assert.True(Modules.Paper.Internal.PaperStore.NeedsSecondEntry(9, 5));
        Assert.True(Modules.Paper.Internal.PaperStore.NeedsSecondEntry(10, 0));
        Assert.False(Modules.Paper.Internal.PaperStore.NeedsSecondEntry(10, 1));
        for (var i = 1; i <= 40; i++)
        {
            await AddAsync(desk, $"{i}", Form(f => f["heartRate"] = 40 + i));
        }

        Assert.Equal("10", await env.ScalarAsync($"select count(*) from paper.form where site_id = '{site}' and second_entry_due and form_no::int <= 10"));
        // 30 more at 1 in 10: all of them, or more than half, does not happen by chance (below 1 in 10 million).
        Assert.InRange(int.Parse(await env.ScalarAsync($"select count(*) from paper.form where site_id = '{site}' and second_entry_due and form_no::int > 10")), 0, 15);
        var entered = await env.ScalarAsync($"select id from paper.current_form where site_id = '{site}' and status = 'entered' limit 1");
        Assert.Equal("not_waiting", await Browser.CodeAsync(await SecondAsync(await StaffAsync("DEO", site), Guid.Parse(entered), Form())));
    }

    [Fact]
    public async Task An_entry_is_never_changed_or_removed_not_even_by_the_owner()
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form());
        foreach (var sql in new[] { $"update paper.entry set day = day where form_id = '{id}'", $"delete from paper.entry where form_id = '{id}'", $"delete from paper.form where id = '{id}'" })
        {
            Assert.Contains("never changed", (await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, sql))).MessageText);
        }
    }

    [Fact]
    public async Task A_paper_form_reaches_no_live_table_and_sends_no_event()
    {
        var (site, desk) = await SiteWithDeskAsync();
        await AddAsync(desk, "1", Form());
        Assert.Equal("0", await env.ScalarAsync($"""
            select (select count(*) from registration.arrival where site_id = '{site}') + (select count(*) from triage.triage where site_id = '{site}')
                 + (select count(*) from triage.arrival_state where site_id = '{site}') + (select count(*) from integration.ehealth_visit_summary where site_id = '{site}')
                 + (select count(*) from platform.outbox o where o::text like '%{site}%')
            """));
    }

    [Theory]
    [InlineData("Nurse")]
    [InlineData("Doctor")]
    [InlineData("Coordinator")]
    [InlineData("Analyst")]
    public async Task Other_roles_get_403(string role)
    {
        var browser = role is "Coordinator" or "Analyst" ? await env.CentralAsync(role) : await StaffAsync(role, await NewSiteAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Forms)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(browser, "1", Form())).StatusCode);
    }

    [Fact]
    public async Task Another_hospital_sees_and_finishes_nothing()
    {
        var (_, desk) = await SiteWithDeskAsync();
        var id = await AddAsync(desk, "1", Form());
        var (_, stranger) = await SiteWithDeskAsync();
        Assert.Equal(0, (await Browser.JsonAsync(await stranger.GetAsync(Forms))).GetProperty("forms").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{Forms}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SecondAsync(stranger, id, Form())).StatusCode);
        await AddAsync(stranger, "1", Form()); // the number is per hospital
    }

    /// <summary>A full form: calm vitals, two Yellow and Green complaints, Yellow as written.</summary>
    internal static JsonObject Form(Action<JsonObject>? change = null)
    {
        var form = new JsonObject
        {
            ["day"] = "2026-08-03",
            ["arrivedAt"] = "2026-08-03T10:00:00+05:30",
            ["examinedAt"] = "2026-08-03T10:12:00+05:30",
            ["ageMonths"] = 40 * 12,
            ["sex"] = "male",
            ["modeOfArrival"] = "walk_in",
            ["respiratoryRate"] = 16,
            ["spo2"] = 98,
            ["heartRate"] = 80,
            ["systolicBp"] = 120,
            ["diastolicBp"] = 80,
            ["avpu"] = "alert",
            ["temperatureC"] = 37.2,
            ["ticked"] = new JsonArray("fever", "headache", "patent_airway"),
            ["zone"] = "yellow",
        };
        change?.Invoke(form);
        return form;
    }

    private static Task<HttpResponseMessage> PostAsync(Browser browser, string formNo, JsonObject values, bool otherPatient = false) =>
        browser.PostAsync(Forms, new { formNo, values, otherPatient });

    private static Task<HttpResponseMessage> SecondAsync(Browser browser, Guid id, JsonObject values) => browser.PostAsync($"{Forms}/{id}/second", new { values });

    private static Task<HttpResponseMessage> SettleAsync(Browser browser, Guid id, JsonObject values, string? reason) => browser.PostAsync($"{Forms}/{id}/settle", new { values, reason });

    private static async Task<Guid> AddAsync(Browser browser, string formNo, JsonObject values)
    {
        var response = await PostAsync(browser, formNo, values);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await Browser.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private Task<string> KeysAsync(Guid id) =>
        env.ScalarAsync($"select string_agg(k, ',' order by k) from paper.entry e cross join jsonb_object_keys(e.content) k where e.form_id = '{id}'");

    /// <summary>An answered photo call of the one person at this new hospital.</summary>
    private async Task<Guid> PhotoCallAsync(Guid site)
    {
        var call = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into ai.call (id, site_id, staff_id, feature, prompt_version, model, outcome, attempts, input_tokens, output_tokens, estimated_cost_usd, started_at, fields, duration_ms)
            select '{call}', '{site}', staff_id, 'paper-photo', 'v1', 'replay', 'suggested', 1, 1, 1, 0, now(), array['spo2'], 1 from identity.staff_role where site_id = '{site}' and role = 'DEO' limit 1
            """);
        return call;
    }

    private async Task<(Guid Site, Browser Desk)> SiteWithDeskAsync()
    {
        var site = await NewSiteAsync();
        return (site, await StaffAsync("DEO", site));
    }

    private async Task<Browser> StaffAsync(string role, Guid site)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, "desk");
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync(role, site)))).StatusCode);
        return browser;
    }

    private async Task<Guid> NewSiteAsync(bool control = true, string until = "2026-09-30")
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into trial.site (id, code, name, is_lead, timezone) values ('{id}', 'T{id.ToString("N")[20..]}', 'Test site', false, 'Asia/Kolkata');
            insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values
              ('{id}', 0, '{(control ? "control" : "training")}', '2026-07-01', '{until}', true), ('{id}', 1, 'triagehub', date '{until}' + 1, '2027-06-30', true);
            insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from) values ('{id}', '{RuleVersion1}', '2026-01-01+05:30');
            """);
        return id;
    }

    private Task SwitchAsync(Guid site, string date, string status) => Sql.ExecuteAsync(env.Database.Superuser, $"""
        insert into trial.schedule_change (id, site_id, kind, to_date, reason_code, requested_by, requested_by_name, requested_at, status)
        values ('{Guid.CreateVersion7()}', '{site}', 'actual', '{date}', 'as_planned', '{Guid.CreateVersion7()}', 'Test coordinator', now(), '{status}')
        """);
}
