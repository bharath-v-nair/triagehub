using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step W11 (ADR 0027): a death decision needs the doctor's own PIN again (a one-use, 2-minute confirmation on the server);
/// earlier zones are never rewritten; MLC can be raised, confirmed or cleared at any time and each action is kept; nothing
/// blocks Left ED after a death; a recorded death leaves the zone counts; brought dead never counts in the waits or the
/// lowering rate. Fail safe: a failed or missing PIN step writes nothing, so the patient stays on the board as living.
/// </summary>
public sealed class DeathAndMlcTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private async Task<Browser> SignedInAsync(string role, string kind = "desk", Guid? site = null)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site ?? SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, site ?? SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private async Task<(Browser Desk, Browser Nurse, Browser Doctor)> StaffAsync(Guid? site = null) =>
        (await SignedInAsync("DEO", site: site), await SignedInAsync("Nurse", "tablet", site), await SignedInAsync("Doctor", "workstation", site));

    private static Task<HttpResponseMessage> Post(Browser browser, string path, object body) => TriageTests.PostAsync(browser, path, body);

    internal static Task<HttpResponseMessage> ConfirmPinAsync(Browser browser, string pin = "4821") =>
        browser.PostAsync("/api/v1/session/confirm-pin", new { pin });

    /// <summary>The doctor's PIN again, then the death decision (ADR 0027 §2).</summary>
    internal static async Task<HttpResponseMessage> DeathAsync(Browser doctor, Guid arrival, string kind = "died_in_ed")
    {
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmPinAsync(doctor)).StatusCode);
        return await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind });
    }

    private static async Task<JsonElement?> BoardItemAsync(Browser browser, Guid arrival)
    {
        var body = await Browser.JsonAsync(await browser.SendAsync(HttpMethod.Get, "/api/v1/board", activity: true));
        return body.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("arrivalId").GetGuid() == arrival).Select(i => (JsonElement?)i.Clone()).FirstOrDefault();
    }

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    [Theory]
    [InlineData("died_in_ed")]
    [InlineData("brought_dead")]
    public async Task A_death_needs_a_doctor_and_their_pin_again_and_without_it_nothing_is_written(string kind)
    {
        env.Clock.Now = TestClock.Start;
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "yellow", "yellow"));

        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmPinAsync(nurse)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(nurse, $"/api/v1/arrivals/{arrival}/disposition", new { kind })).StatusCode);

        var bare = await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind });
        Assert.Equal(HttpStatusCode.Forbidden, bare.StatusCode);
        Assert.Equal("pin_required", await Browser.CodeAsync(bare));

        var wrong = await ConfirmPinAsync(doctor, "1111");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("pin_rejected", await Browser.CodeAsync(wrong));
        Assert.Equal("pin_required", await Browser.CodeAsync(await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind })));

        // Fail safe: still the living patient, in their zone, with the timer running.
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.disposition where arrival_id = '{arrival}'"));
        var row = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.Equal("yellow", row.GetProperty("zone").GetString());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("nextRetriageDueAt").ValueKind);

        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, arrival, kind)).StatusCode);
        Assert.Equal("black|decided", await ScalarAsync($"select current_zone || '|' || status from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync("select count(*) from audit.audit_log where action = 'session.pin_confirmed' and actor_id = " +
            $"(select doctor_id from triage.disposition where arrival_id = '{arrival}')"));
        Assert.Equal("1", await ScalarAsync("select count(*) from audit.audit_log where action = 'session.pin_failed' and actor_id = " +
            $"(select doctor_id from triage.disposition where arrival_id = '{arrival}')"));
    }

    [Fact]
    public async Task A_pin_confirmation_is_used_once_and_expires_after_two_minutes()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, _, doctor) = await StaffAsync();
        var (first, _) = await TriageTests.RegisterAsync(desk);
        var (second, _) = await TriageTests.RegisterAsync(desk);
        var (third, _) = await TriageTests.RegisterAsync(desk);

        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmPinAsync(doctor)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{first}/disposition", new { kind = "brought_dead" })).StatusCode);
        Assert.Equal("pin_required", await Browser.CodeAsync(await Post(doctor, $"/api/v1/arrivals/{second}/disposition", new { kind = "brought_dead" })));

        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmPinAsync(doctor)).StatusCode);
        env.Clock.Now = env.Clock.Now.AddSeconds(121);
        Assert.Equal("pin_required", await Browser.CodeAsync(await Post(doctor, $"/api/v1/arrivals/{third}/disposition", new { kind = "brought_dead" })));

        // A living outcome needs no PIN step.
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{second}/disposition", new { kind = "discharged" })).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_pins_block_the_pin_until_a_password_sign_in()
    {
        env.Clock.Now = TestClock.Start;
        var doctor = await SignedInAsync("Doctor", "workstation");
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmPinAsync(doctor, "0000")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Locked, (await ConfirmPinAsync(doctor, "0000")).StatusCode);
        var right = await ConfirmPinAsync(doctor);
        Assert.Equal(HttpStatusCode.Locked, right.StatusCode);
        Assert.Equal("pin_blocked", await Browser.CodeAsync(right));
        Assert.Equal(HttpStatusCode.BadRequest, (await ConfirmPinAsync(doctor, "12")).StatusCode);
    }

    [Fact]
    public async Task A_death_never_rewrites_the_earlier_zones()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "yellow", "yellow"));
        await Post(doctor, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now.AddSeconds(1), "red", "red", TriageTests.Inputs(i => i["heartRate"] = 130)));

        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, arrival)).StatusCode);

        Assert.Equal("1:yellow,2:red", await ScalarAsync(
            $"select string_agg(seq || ':' || confirmed_zone, ',' order by seq) from triage.triage where arrival_id = '{arrival}'"));
        Assert.Equal("black", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Mlc_can_be_set_any_time_each_action_is_kept_and_nothing_blocks_body_release()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        Assert.Equal(JsonValueKind.Null, (await BoardItemAsync(nurse, arrival))!.Value.GetProperty("mlc").ValueKind);

        // Before any triage, by a nurse: the board row shows "possible".
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/mlc", new { action = "raised", at = env.Clock.Now })).StatusCode);
        Assert.Equal("possible", (await BoardItemAsync(nurse, arrival))!.Value.GetProperty("mlc").GetString());

        env.Clock.Now = env.Clock.Now.AddSeconds(1);
        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, arrival, "brought_dead")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{arrival}/mlc", new { action = "confirmed", at = env.Clock.Now })).StatusCode);
        var dead = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.Equal("confirmed", dead.GetProperty("mlc").GetString());
        Assert.False(string.IsNullOrEmpty(dead.GetProperty("decision").GetProperty("doctorName").GetString()));

        // A confirmed MLC never blocks the body leaving the ED.
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/left-ed", new { })).StatusCode);

        // After Left ED: a late correction is still recorded (police intimation comes late).
        env.Clock.Now = env.Clock.Now.AddSeconds(1);
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{arrival}/mlc", new { action = "cleared", at = env.Clock.Now, note = "Natural death, no police case" })).StatusCode);
        Assert.Equal("raised:Nurse:possible,confirmed:Doctor:confirmed,cleared:Doctor:cleared", await ScalarAsync(
            $"select string_agg(action || ':' || role || ':' || status, ',' order by received_at, id) from triage.mlc_event where arrival_id = '{arrival}'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.mlc_event where arrival_id = '{arrival}' and by_staff_id is null"));
    }

    [Fact]
    public async Task A_recorded_death_leaves_the_zone_counts_and_the_desk_flag_still_counts_as_waiting()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, nurse, doctor) = await StaffAsync();
        var (device, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "workstation");
        var before = await Browser.JsonAsync(await device.GetAsync("/api/v1/pulse"));
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "red", "red", TriageTests.Inputs(i => i["heartRate"] = 130)));
        var flagged = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: new { broughtDeadAwaitingDoctor = true }), activity: true);
        Assert.Equal(HttpStatusCode.Created, flagged.StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, arrival)).StatusCode);
        var after = await Browser.JsonAsync(await device.GetAsync("/api/v1/pulse"));

        Assert.Equal(before.GetProperty("red").GetInt32(), after.GetProperty("red").GetInt32());
        Assert.Equal(before.GetProperty("waiting").GetInt32() + 1, after.GetProperty("waiting").GetInt32());
        Assert.Equal(before.GetProperty("deceased").GetInt32() + 1, after.GetProperty("deceased").GetInt32());
    }

    [Fact]
    public async Task Brought_dead_never_counts_in_the_waits_or_the_lowering_rate()
    {
        var now = new DateTimeOffset(2026, 12, 9, 14, 0, 0, Ist);
        var site = SessionEnvironment.Site2;
        await Sql.ExecuteAsync(env.Database.Superuser,
            "insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) " +
            $"values ('{site}', 0, 'triagehub', '2026-12-01', '2026-12-31', false)");
        env.Clock.Now = now.AddMinutes(-40).ToUniversalTime();
        var (desk, nurse, doctor) = await StaffAsync(site);
        var (living, _) = await TriageTests.RegisterAsync(desk);
        var (dead, _) = await TriageTests.RegisterAsync(desk);

        // Mid-minute, so whole-minute waits do not depend on sub-second rounding.
        env.Clock.Now = now.AddMinutes(-35.5).ToUniversalTime();
        await Post(nurse, $"/api/v1/arrivals/{living}/triages", LoweringRateTests.Triage(env.Clock.Now, "yellow", "yellow"));
        env.Clock.Now = now.AddMinutes(-29.5).ToUniversalTime();
        await Post(doctor, $"/api/v1/arrivals/{living}/seen", new { });
        // A triage wrongly started on a body, lowered: it must not count.
        env.Clock.Now = now.AddMinutes(-25).ToUniversalTime();
        await Post(nurse, $"/api/v1/arrivals/{dead}/triages", LoweringRateTests.Triage(env.Clock.Now, "yellow", "green", "clinical_judgement"));
        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, dead, "brought_dead")).StatusCode);

        env.Clock.Now = now.ToUniversalTime();
        var (central, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var coordinator = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await central.SignInAsync(SessionEnvironment.UserName(coordinator), totp: SessionEnvironment.TotpAt(now))).StatusCode);
        var body = await Browser.JsonAsync(await central.GetAsync("/api/v1/overview/sites"));
        var row = body.GetProperty("sites").EnumerateArray().Single(s => s.GetProperty("siteId").GetGuid() == site);

        var today = row.GetProperty("today");
        Assert.Equal(2, today.GetProperty("arrivals").GetInt32());
        Assert.Equal(1, today.GetProperty("triaged").GetInt32());
        Assert.Equal(4, today.GetProperty("doorToTriageMinutes").GetInt32());
        Assert.Equal(1, today.GetProperty("seenByDoctor").GetInt32());
        Assert.Equal(10, today.GetProperty("doorToDoctorMinutes").GetInt32());
        var lowering = row.GetProperty("periods").EnumerateArray().Single().GetProperty("lowering");
        Assert.Equal(1, lowering.GetProperty("triages").GetInt32());
        Assert.Equal(0, lowering.GetProperty("lowered").GetInt32());
    }

    [Fact]
    public async Task A_death_on_an_arrival_already_decided_keeps_its_conflict_row_even_without_the_pin_step()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, _, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "admitted_ward" })).StatusCode);

        // ADR 0015 B7 first: the second disposition is a conflict, kept, whether or not the PIN was confirmed.
        var late = await Post(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "died_in_ed" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("1", await ScalarAsync($"select count(*) from platform.sync_conflict where arrival_id = '{arrival}'"));
        Assert.Equal("admitted_ward", await ScalarAsync($"select kind from triage.disposition where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_recorded_death_carries_no_alert_on_the_board_and_the_badge_goes_when_mlc_is_cleared()
    {
        env.Clock.Now = TestClock.Start;
        var (desk, nurse, doctor) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        // Heart rate 130 is Red by the rules; Green confirmed: a triage alert.
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "green", "green", TriageTests.Inputs(i => i["heartRate"] = 130)));
        Assert.NotEqual(JsonValueKind.Null, (await BoardItemAsync(doctor, arrival))!.Value.GetProperty("alert").ValueKind);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/mlc", new { action = "raised", at = env.Clock.Now });
        env.Clock.Now = env.Clock.Now.AddSeconds(1);
        await Post(doctor, $"/api/v1/arrivals/{arrival}/mlc", new { action = "cleared", at = env.Clock.Now, note = "Fall at home, no police case" });

        Assert.Equal(HttpStatusCode.Created, (await DeathAsync(doctor, arrival)).StatusCode);

        var row = (await BoardItemAsync(doctor, arrival))!.Value;
        Assert.Equal(JsonValueKind.Null, row.GetProperty("alert").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("mlc").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("nextRetriageDueAt").ValueKind);
    }
}
