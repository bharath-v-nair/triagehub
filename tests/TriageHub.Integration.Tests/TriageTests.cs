using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step 1.6a: append-only triages, the server's re-evaluation (ADR 0007; review S11), the two times (ADR 0005; review S3),
/// one-time disposition with a <c>sync_conflict</c> row (ADR 0015 B7), the token-linked stub merge (ADR 0015 B4) and the
/// re-triage list (N31; review S12). The server never lowers the nurse's zone; it raises a board alert. A nurse's lowering of Red is the one case it keeps Red (ADR 0023; ZoneLoweringTests).
/// Every test makes its own arrivals, staff and devices; tests that roll out rule versions make their own site.
/// </summary>
public sealed class TriageTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    internal static readonly Guid RuleV1 = Guid.Parse("01930000-0010-7000-8000-000000000001");

    /// <summary>Rule version 2 (step R1): "No pulse" and the cervical-spine answer.</summary>
    internal static readonly Guid RuleV2 = Guid.Parse("01930000-0010-7000-8000-000000000002");

    private static readonly JsonObject AdultFever = JsonNode.Parse("""
        {"ageMonths": 360, "sex": "male", "pregnancy": null, "airway": "patent", "stridor": false, "respiratoryRate": 16, "spo2": 98,
         "heartRate": 80, "systolicBp": 120, "diastolicBp": 80, "avpu": "alert", "gcs": 15, "cervicalSpineInjury": false,
         "singleBreathCount": null, "grbsMgDl": null, "fetalHeartRate": null, "burnBsaPercent": null, "fallStairs": null,
         "fallHeightMultiple": null, "complaints": ["fever"], "injuries": [], "mechanism": [], "temperatureC": 38.4}
        """)!.AsObject();

    internal static JsonObject Inputs(Action<JsonObject>? change = null)
    {
        var inputs = AdultFever.DeepClone().AsObject();
        change?.Invoke(inputs);
        return inputs;
    }

    /// <summary>The adult-with-fever inputs as a v2 device sends them: cervical spine answered "no", "No pulse" not ticked.</summary>
    internal static JsonObject InputsV2(Action<JsonObject>? change = null) => Inputs(i =>
    {
        i.Remove("cervicalSpineInjury");
        i["cervicalSpine"] = "no";
        i["noPulse"] = false;
        change?.Invoke(i);
    });

    internal static object Triage(DateTimeOffset performedAt, string suggested = "green", string confirmed = "green", JsonObject? inputs = null,
        Guid? ruleVersionId = null, string? overrideReason = null, string? stubToken = null) => new
        {
            performedAt,
            ruleVersionId = ruleVersionId ?? RuleV1,
            inputs = inputs ?? Inputs(),
            suggestedZone = suggested,
            firedRules = Array.Empty<string>(),
            confirmedZone = confirmed,
            overrideReason,
            stubToken,
        };

    private async Task<Browser> SignedInAsync(string role, Guid site, ApiFactory? api = null, string kind = "tablet")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind, api);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    internal static async Task<(Guid Id, string Token)> RegisterAsync(Browser desk)
    {
        var response = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(), activity: true);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        return (body.GetProperty("arrivalId").GetGuid(), body.GetProperty("token").GetString()!);
    }

    internal static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object body, DateTimeOffset? deviceTime = null, Guid? key = null) =>
        browser.SendAsync(HttpMethod.Post, path, body, activity: true, tweak: request =>
        {
            if (deviceTime is { } at)
            {
                request.Headers.Add("X-Device-Time", at.ToString("O"));
            }

            if (key is not null)
            {
                request.Headers.Remove("Idempotency-Key");
                request.Headers.Add("Idempotency-Key", key.ToString());
            }
        });

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    /// <summary>A site of the test's own, so the rule versions it rolls out are seen by no other test.</summary>
    private async Task<Guid> NewSiteAsync(params (Guid Version, DateTimeOffset From)[] rollouts)
    {
        var site = Guid.CreateVersion7();
        var sql = $"insert into trial.site (id, code, name, is_lead, timezone) values ('{site}', 'T{site.ToString("N")[^8..]}', 'Test site', false, 'Asia/Kolkata');";
        foreach (var (version, from) in rollouts)
        {
            sql += $"insert into rules.site_rule_rollout (site_id, rule_version_id, effective_from) values ('{site}', '{version}', '{from:O}');";
        }

        await Sql.ExecuteAsync(env.Database.Superuser, sql);
        return site;
    }

    /// <summary>A published copy of v1 in which Fever is a Red item, so Adult + Fever is Green under v1 and Red under it.</summary>
    private async Task<Guid> FeverIsRedVersionAsync()
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $$"""
            insert into rules.rule_version (id, rule_set, version_no, status, definition, retriage_minutes, published_at)
            select '{{id}}', 'test-' || '{{id:N}}', 2, 'published',
                   jsonb_set(definition, '{rules}', (select jsonb_agg(case when r->>'id' = 'fever' then jsonb_set(r, '{zone}', '"red"') else r end order by n)
                                                   from jsonb_array_elements(definition->'rules') with ordinality as e (r, n))),
                   retriage_minutes, now()
              from rules.rule_version where id = '{{RuleV1}}'
            """);
        return id;
    }

    private Task<long> OutboxCountAsync(string type, Guid arrivalId, string? payloadContains = null) =>
        Sql.ScalarAsync<long>(env.Database.Superuser,
            $"select count(*) from platform.outbox where type = '{type}' and entity_id = '{arrivalId}'" + (payloadContains is null ? "" : $" and payload::text like '%{payloadContains}%'"));

    [Fact]
    public async Task The_active_rule_version_is_the_one_rolled_out_to_the_site()
    {
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);

        var body = await Browser.JsonAsync(await nurse.SendAsync(HttpMethod.Get, "/api/v1/rules/active"));

        Assert.Equal(RuleV1, body.GetProperty("ruleVersionId").GetGuid());
        Assert.Equal(60, body.GetProperty("retriageMinutes").GetProperty("green").GetInt32());
        Assert.True(body.GetProperty("rules").GetArrayLength() > 100);
    }

    [Fact]
    public async Task Rule_version_2_is_published_and_the_seed_rolls_it_out_at_every_site_from_9_November()
    {
        Assert.Equal("published 2", await ScalarAsync($"select status || ' ' || version_no from rules.rule_version where id = '{RuleV2}'"));
        Assert.Equal("7", await ScalarAsync($"""
            select count(*) from rules.site_rule_rollout
             where rule_version_id = '{RuleV2}' and effective_from = timestamptz '2026-11-09 00:00+05:30'
               and site_id in (select ('01930000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid from generate_series(1, 7) as n)
            """));
    }

    [Fact]
    public async Task On_rule_version_2_no_pulse_and_unresponsive_is_red_and_the_server_keeps_the_doctor_now_alert()
    {
        var site = await NewSiteAsync((RuleV2, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);
        var inputs = InputsV2(i => { i["noPulse"] = true; i["heartRate"] = null; i["avpu"] = "unresponsive"; i["gcs"] = null; });

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, "red", "red", inputs, RuleV2)));

        Assert.Equal("red", triage.GetProperty("serverZone").GetString());
        Assert.Equal(RuleV2, triage.GetProperty("serverRuleVersionId").GetGuid());
        Assert.False(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal(0, triage.GetProperty("validationFlags").GetArrayLength());
        var alerts = await ScalarAsync($"select server_result -> '{RuleV2}' ->> 'alerts' from triage.triage where arrival_id = '{arrival}'");
        Assert.Equal("""["alert_no_pulse_unresponsive"]""", alerts);
    }

    [Fact]
    public async Task On_rule_version_2_a_cervical_spine_not_assessed_never_lets_the_server_agree_with_green()
    {
        var site = await NewSiteAsync((RuleV2, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            Triage(env.Clock.Now, "green", "green", InputsV2(i => i["cervicalSpine"] = "not_assessed"), RuleV2)));

        Assert.Equal("incomplete", triage.GetProperty("serverZone").GetString());
        Assert.True(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal("not_assessed", await ScalarAsync($"select inputs ->> 'cervicalSpine' from triage.triage where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_v1_device_on_a_v2_site_is_never_judged_green_without_the_cervical_spine_answer()
    {
        var switchAt = env.Clock.Now.AddHours(-2);
        var site = await NewSiteAsync((RuleV1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), (RuleV2, switchAt));
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);

        // An offline tablet still on v1 sends the old tick box (false = unticked, which v1 could not tell from "not assessed").
        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(switchAt.AddHours(1))));

        Assert.Contains("stale_rule_version", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("incomplete", triage.GetProperty("serverZone").GetString());
        Assert.Equal(RuleV2, triage.GetProperty("serverRuleVersionId").GetGuid());
        Assert.True(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "stale_rule_version"));
    }

    [Fact]
    public async Task A_triage_is_stored_with_the_server_re_evaluation_and_sets_the_arrival_state()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);
        var performedAt = env.Clock.Now.AddMinutes(-1);

        var response = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(performedAt));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var triage = await Browser.JsonAsync(response);
        Assert.Equal(1, triage.GetProperty("seq").GetInt32());
        Assert.Equal("green", triage.GetProperty("serverZone").GetString());
        Assert.False(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal(0, triage.GetProperty("validationFlags").GetArrayLength());
        Assert.Equal("green|waiting|triaged", await ScalarAsync($"select current_zone || '|' || status || '|' || stage from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(performedAt.AddMinutes(60).ToUnixTimeSeconds().ToString(),
            await ScalarAsync($"select extract(epoch from next_retriage_due_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("TriageRecorded", arrival));
        Assert.Equal(0, await OutboxCountAsync("TriageAlert", arrival));
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.triage' and action = 'insert' and after->>'arrival_id' = '{arrival}'"));
    }

    [Fact]
    public async Task Triages_are_append_only_for_the_runtime_roles()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now));

        foreach (var role in new[] { env.Database.App, env.Database.System })
        {
            foreach (var sql in new[] { $"update triage.triage set confirmed_zone = 'red' where arrival_id = '{arrival}'", $"delete from triage.triage where arrival_id = '{arrival}'",
                $"update triage.disposition set kind = 'discharged' where arrival_id = '{arrival}'", $"delete from triage.disposition where arrival_id = '{arrival}'" })
            {
                var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<object>(role, sql, Sql.SiteScope(SessionEnvironment.Site1)));
                Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            }
        }

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await nurse.SendAsync(HttpMethod.Put, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now), activity: true)).StatusCode);
    }

    [Fact]
    public async Task A_server_result_more_urgent_than_the_device_raises_a_board_alert_and_keeps_the_nurses_zone()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        // Heart rate 130 is Red on the form; the device (drifted or tampered) suggested Green.
        var response = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, "green", "green", Inputs(i => i["heartRate"] = 130)));

        var triage = await Browser.JsonAsync(response);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("red", triage.GetProperty("serverZone").GetString());
        Assert.True(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal("green", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "more_urgent"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "mismatch"));
    }

    [Fact]
    public async Task A_nurse_override_below_the_server_zone_is_kept_and_alerted_but_not_a_mismatch()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            Triage(env.Clock.Now, "yellow", "green", Inputs(i => i["complaints"] = new JsonArray("drug_overdose")), overrideReason: "Anxious, settled on rest")));

        Assert.False(triage.GetProperty("mismatch").GetBoolean());
        Assert.Equal("green", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "more_urgent"));
    }

    [Fact]
    public async Task Missing_vitals_never_let_the_server_agree_with_a_green_suggestion()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            Triage(env.Clock.Now, "green", "green", Inputs(i => { i.Remove("spo2"); i.Remove("temperatureC"); }))));

        Assert.Equal("incomplete", triage.GetProperty("serverZone").GetString());
        Assert.True(triage.GetProperty("mismatch").GetBoolean());
        Assert.Contains("temperature_missing", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "mismatch"));
    }

    [Fact]
    public async Task An_unknown_rule_version_is_stored_flagged_and_re_evaluated_with_the_version_in_effect()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        var response = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, ruleVersionId: Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var triage = await Browser.JsonAsync(response);
        Assert.Contains("unknown_rule_version", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("green", triage.GetProperty("serverZone").GetString());
        Assert.Equal(RuleV1, triage.GetProperty("serverRuleVersionId").GetGuid());
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "unknown_rule_version"));
    }

    [Fact]
    public async Task A_superseded_version_used_after_the_switch_is_flagged_and_the_version_in_effect_raises_the_alert()
    {
        var v2 = await FeverIsRedVersionAsync();
        var switchAt = env.Clock.Now.AddHours(-2);
        var site = await NewSiteAsync((RuleV1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), (v2, switchAt));
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);

        // An offline tablet still on v1, an hour after the site switched to v2.
        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(switchAt.AddHours(1))));

        Assert.Contains("stale_rule_version", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("red", triage.GetProperty("serverZone").GetString());
        Assert.Equal(v2, triage.GetProperty("serverRuleVersionId").GetGuid());
        Assert.Equal("green", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "stale_rule_version"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", arrival, "more_urgent"));
    }

    [Fact]
    public async Task A_triage_performed_before_the_switch_is_judged_by_the_version_then_in_effect_even_if_received_after()
    {
        var v2 = await FeverIsRedVersionAsync();
        var switchAt = env.Clock.Now.AddMinutes(-30);
        var site = await NewSiteAsync((RuleV1, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)), (v2, switchAt));
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(switchAt.AddMinutes(-10)), deviceTime: env.Clock.Now));

        Assert.Equal(0, triage.GetProperty("validationFlags").GetArrayLength());
        Assert.Equal("green", triage.GetProperty("serverZone").GetString());
        Assert.Equal(RuleV1, triage.GetProperty("serverRuleVersionId").GetGuid());
        Assert.Equal(0, await OutboxCountAsync("TriageAlert", arrival));
    }

    [Fact]
    public async Task A_site_with_no_rule_version_in_effect_stores_the_triage_and_alerts()
    {
        var site = await NewSiteAsync();
        var desk = await SignedInAsync("DEO", site, kind: "desk");
        var nurse = await SignedInAsync("Nurse", site);
        var (arrival, _) = await RegisterAsync(desk);

        var response = await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, "red", "red", Inputs(i => i["heartRate"] = 130)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var triage = await Browser.JsonAsync(response);
        Assert.Contains("no_rule_version_in_effect", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("red", triage.GetProperty("serverZone").GetString());
        Assert.Equal("red", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_device_clock_off_by_more_than_two_minutes_is_corrected_and_flagged()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);
        var now = env.Clock.Now;

        // The tablet's clock runs 10 minutes fast: it says the triage was 1 minute ago by its own clock.
        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(now.AddMinutes(9)), deviceTime: now.AddMinutes(10)));

        Assert.Contains("clock_skew", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(now.AddMinutes(9).ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from performed_at)::bigint from triage.triage where arrival_id = '{arrival}'"));
        Assert.Equal(now.AddMinutes(-1).ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from clinical_at)::bigint from triage.triage where arrival_id = '{arrival}'"));
        Assert.Equal(now.AddMinutes(59).ToUnixTimeSeconds().ToString(),
            await ScalarAsync($"select extract(epoch from next_retriage_due_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_future_performed_at_without_a_device_clock_is_clamped_to_receipt_and_flagged()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now.AddHours(3))));

        Assert.Contains("performed_at_in_future", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(env.Clock.Now.ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from clinical_at)::bigint from triage.triage where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_late_offline_triage_older_than_the_latest_does_not_change_the_zone()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);
        var now = env.Clock.Now;

        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(now.AddMinutes(-5), "red", "red", Inputs(i => i["heartRate"] = 130)));
        var late = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(now.AddMinutes(-20))));

        Assert.Equal(2, late.GetProperty("seq").GetInt32());
        Assert.Equal("red", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(now.AddMinutes(10).ToUnixTimeSeconds().ToString(),
            await ScalarAsync($"select extract(epoch from next_retriage_due_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Only_clinical_staff_triage_and_a_malformed_body_is_rejected()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, _) = await RegisterAsync(desk);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(desk, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, confirmed: "black"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            new { performedAt = env.Clock.Now, ruleVersionId = RuleV1, inputs = new[] { 1 }, suggestedZone = "green", confirmedZone = "green" })).StatusCode);
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_nurse_of_another_site_cannot_triage_dispose_or_list_an_arrival()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var otherNurse = await SignedInAsync("Nurse", SessionEnvironment.Site2);
        var otherDoctor = await SignedInAsync("Doctor", SessionEnvironment.Site2, kind: "desk");
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now.AddHours(-3)));

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(otherNurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(otherDoctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(otherDoctor, $"/api/v1/arrivals/{arrival}/seen", new { })).StatusCode);
        var list = await Browser.JsonAsync(await otherNurse.SendAsync(HttpMethod.Get, "/api/v1/board/retriage", activity: true));
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("arrivalId").GetGuid() == arrival);
        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.disposition where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_second_disposition_is_a_409_with_a_conflict_row_and_the_first_is_kept()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var otherDoctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now));
        var version = await ScalarAsync($"select version from registration.arrival where id = '{arrival}'");

        var first = await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "admitted_ward" });
        var secondKey = Guid.CreateVersion7();
        var second = await PostAsync(otherDoctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged", note = "Sent home" }, key: secondKey);
        var resent = await PostAsync(otherDoctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged", note = "Sent home" }, key: secondKey);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, resent.StatusCode);
        Assert.True(resent.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal("admitted_ward", await ScalarAsync($"select kind from triage.disposition where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{arrival}' and kind = 'second_disposition' and status = 'open'"));
        Assert.Equal("discharged", await ScalarAsync($"select payload->>'kind' from platform.sync_conflict where arrival_id = '{arrival}'"));
        Assert.Equal("decided|decided|green", await ScalarAsync($"select status || '|' || stage || '|' || current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal((int.Parse(version) + 1).ToString(), await ScalarAsync($"select version from registration.arrival where id = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("DispositionRecorded", arrival));
    }

    [Fact]
    public async Task Only_a_doctor_records_a_disposition_and_only_a_death_sets_black()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, "red", "red", Inputs(i => i["heartRate"] = 130)));

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "died_in_ed" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "died" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "died_in_ed" })).StatusCode);

        Assert.Equal("black|decided", await ScalarAsync($"select current_zone || '|' || status from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task An_absconded_patient_never_gets_a_first_doctor_time_and_a_seen_one_keeps_it()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var (absconded, _) = await RegisterAsync(desk);
        var (seen, _) = await RegisterAsync(desk);

        await PostAsync(doctor, $"/api/v1/arrivals/{absconded}/disposition", new { kind = "absconded" });
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(doctor, $"/api/v1/arrivals/{seen}/seen", new { })).StatusCode);
        await PostAsync(doctor, $"/api/v1/arrivals/{seen}/disposition", new { kind = "discharged" });

        Assert.Equal("", await ScalarAsync($"select first_doctor_at from triage.disposition where arrival_id = '{absconded}'"));
        Assert.Equal(env.Clock.Now.ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from first_doctor_at)::bigint from triage.disposition where arrival_id = '{seen}'"));
    }

    [Fact]
    public async Task A_triage_after_a_death_decision_is_kept_flagged_and_keeps_black()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "brought_dead" });

        var triage = await Browser.JsonAsync(await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now)));

        Assert.Contains("after_disposition", triage.GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("black|decided", await ScalarAsync($"select current_zone || '|' || status from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task An_offline_stub_triage_is_merged_into_the_desk_arrival_with_the_same_token()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var (arrival, token) = await RegisterAsync(desk);
        var stub = Guid.CreateVersion7();

        var response = await PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages", Triage(env.Clock.Now.AddMinutes(-3), "red", "red", Inputs(i => i["heartRate"] = 130), stubToken: token));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(arrival, (await Browser.JsonAsync(response)).GetProperty("arrivalId").GetGuid());
        Assert.Equal(arrival.ToString(), await ScalarAsync($"select arrival_id from triage.triage where stub_arrival_id = '{stub}'"));
        Assert.Equal("red", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.triage' and after->>'stub_arrival_id' = '{stub}' and after->>'arrival_id' = '{arrival}'"));
        Assert.Equal(1, await OutboxCountAsync("StubMerged", arrival));
    }

    [Fact]
    public async Task A_stub_triage_with_no_matching_token_is_kept_as_a_conflict_and_alerted()
    {
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var stub = Guid.CreateVersion7();

        var response = await PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages", Triage(env.Clock.Now, "red", "red", Inputs(i => i["heartRate"] = 130), stubToken: "Z9-99"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("stub_unmatched", (await Browser.JsonAsync(response)).GetProperty("validationFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal("1", await ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{stub}' and kind = 'stub_merge'"));
        Assert.Equal(1, await OutboxCountAsync("TriageAlert", stub, "stub_unmatched"));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(nurse, $"/api/v1/arrivals/{Guid.CreateVersion7()}/triages", Triage(env.Clock.Now))).StatusCode);
    }

    [Fact]
    public async Task A_stub_triage_that_syncs_before_the_desk_arrival_is_merged_when_the_arrival_arrives()
    {
        // Both offline (ADR 0015 B4): the tablet's Red stub triage reaches the server before the desk's registration.
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var token = $"D{Random.Shared.Next(100, 999)}-{Random.Shared.Next(1000, 9999)}";
        var stub = Guid.CreateVersion7();
        await PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages", Triage(env.Clock.Now.AddMinutes(-4), "red", "red", Inputs(i => i["heartRate"] = 130), stubToken: token));

        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: new { token }), activity: true);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var arrival = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();
        var dispatcher = env.Api.Services.GetRequiredService<TriageHub.BuildingBlocks.Platform.OutboxDispatcher>();
        while (await dispatcher.DispatchBatchAsync(CancellationToken.None) > 0)
        {
        }

        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}' and stub_arrival_id = '{stub}' and 'stub_merged_late' = any (validation_flags)"));
        Assert.Equal("red", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal(env.Clock.Now.AddMinutes(11).ToUnixTimeSeconds().ToString(),
            await ScalarAsync($"select extract(epoch from next_retriage_due_at)::bigint from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("resolved", await ScalarAsync($"select status from platform.sync_conflict where arrival_id = '{stub}' and kind = 'stub_merge'"));
        Assert.Equal(1, await OutboxCountAsync("StubMerged", arrival));
    }

    [Fact]
    public async Task A_stub_id_that_belongs_to_another_site_is_stored_at_the_callers_site_without_a_leak()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse1 = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var nurse2 = await SignedInAsync("Nurse", SessionEnvironment.Site2);
        var (arrival, _) = await RegisterAsync(desk);
        await PostAsync(nurse1, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now));

        var response = await PostAsync(nurse2, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now, stubToken: "Z8-88"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.triage where arrival_id = '{arrival}' and site_id = '{SessionEnvironment.Site2}'"));
    }

    [Fact]
    public async Task A_triaged_patient_flagged_brought_dead_stays_on_the_re_triage_list()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1);
        var response = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: new { broughtDeadAwaitingDoctor = true }), activity: true);
        var arrival = (await Browser.JsonAsync(response)).GetProperty("arrivalId").GetGuid();

        await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", Triage(env.Clock.Now.AddMinutes(-14), "red", "red", Inputs(i => i["heartRate"] = 130)));

        var list = await Browser.JsonAsync(await nurse.SendAsync(HttpMethod.Get, "/api/v1/board/retriage", activity: true));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("arrivalId").GetGuid() == arrival);
    }

    [Fact]
    public async Task Seen_and_disposition_keep_the_device_time_and_flag_a_skewed_clock()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, kind: "desk");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, kind: "desk");
        var (arrival, _) = await RegisterAsync(desk);
        var now = env.Clock.Now;

        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/seen", new { performedAt = now.AddMinutes(-20) });
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged", performedAt = now.AddMinutes(5) }, deviceTime: now.AddMinutes(10));

        Assert.Equal(now.AddMinutes(-20).ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from first_doctor_at)::bigint from triage.disposition where arrival_id = '{arrival}'"));
        Assert.Equal(now.AddMinutes(-5).ToUnixTimeSeconds().ToString(), await ScalarAsync($"select extract(epoch from at)::bigint from triage.disposition where arrival_id = '{arrival}'"));
        Assert.Equal("{clock_skew}", await ScalarAsync($"select validation_flags::text from triage.disposition where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_due_re_triage_appears_on_the_list_within_60_seconds_for_waiting_and_in_treatment_patients()
    {
        // N31 with clock control; S12: a patient in treatment stays on the list, a closed one leaves it.
        var clock = new TestClock { Now = env.Clock.Now };
        await using var api = env.Create(clock: clock);
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1, api, "desk");
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, api);
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1, api, "desk");
        var (waiting, _) = await RegisterAsync(desk);
        var (treated, _) = await RegisterAsync(desk);
        var (closed, _) = await RegisterAsync(desk);
        var start = clock.Now;
        await PostAsync(nurse, $"/api/v1/arrivals/{waiting}/triages", Triage(start));
        await PostAsync(nurse, $"/api/v1/arrivals/{treated}/triages", Triage(start, "red", "red", Inputs(i => i["heartRate"] = 130)));
        await PostAsync(nurse, $"/api/v1/arrivals/{closed}/triages", Triage(start, "red", "red", Inputs(i => i["heartRate"] = 130)));
        await PostAsync(doctor, $"/api/v1/arrivals/{treated}/seen", new { });
        await PostAsync(doctor, $"/api/v1/arrivals/{closed}/disposition", new { kind = "admitted_icu" });
        await PostAsync(nurse, $"/api/v1/arrivals/{closed}/left-ed", new { });

        async Task<Dictionary<Guid, JsonElement>> ListAsync(Browser browser)
        {
            var body = await Browser.JsonAsync(await browser.SendAsync(HttpMethod.Get, "/api/v1/board/retriage", activity: true));
            return body.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("arrivalId").GetGuid(), item => item.Clone());
        }

        // Steps under the 15-minute idle limit, so the nurse's session stays open.
        var lists = new Dictionary<double, Dictionary<Guid, JsonElement>>();
        foreach (var minutes in new[] { 10, 15.5, 25, 35, 45, 55, 60.5 })
        {
            clock.Now = start.AddMinutes(minutes);
            lists[minutes] = await ListAsync(nurse);
        }

        var (early, redDue, greenDue) = (lists[10], lists[15.5], lists[60.5]);

        Assert.DoesNotContain(waiting, early.Keys);
        Assert.Equal("due_soon", early[treated].GetProperty("timerState").GetString());
        Assert.Equal("in_treatment", redDue[treated].GetProperty("status").GetString());
        Assert.Equal("overdue", redDue[treated].GetProperty("timerState").GetString());
        Assert.DoesNotContain(waiting, redDue.Keys);
        Assert.Equal("overdue", greenDue[waiting].GetProperty("timerState").GetString());
        Assert.Equal("critical", greenDue[treated].GetProperty("timerState").GetString());
        Assert.DoesNotContain(closed, greenDue.Keys);
        Assert.False(greenDue[waiting].TryGetProperty("displayName", out _));
    }
}
