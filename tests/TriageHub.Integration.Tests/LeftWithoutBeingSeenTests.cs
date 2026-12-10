using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step W10 (ADR 0026): each Call is counted; after 3 unanswered calls the patient is "presumed left", which changes nothing
/// about urgency; a nurse confirms after a hall check and the arrival closes as LWBS with no disposition. "Still here", a
/// triage or a doctor contact undoes the count. Fail safe: Red, "no signs of life", doctor-seen and decided patients are never LWBS.
/// </summary>
public sealed class LeftWithoutBeingSeenTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> SignedInAsync(string role, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static Task<HttpResponseMessage> Post(Browser browser, string path, object body) => TriageTests.PostAsync(browser, path, body);

    private static async Task<JsonElement?> BoardItemAsync(Browser browser, Guid arrival)
    {
        var body = await Browser.JsonAsync(await browser.SendAsync(HttpMethod.Get, "/api/v1/board", activity: true));
        return body.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("arrivalId").GetGuid() == arrival).Select(i => (JsonElement?)i.Clone()).FirstOrDefault();
    }

    private async Task<(Browser Desk, Browser Nurse, Browser Doctor)> StaffAsync() =>
        (await SignedInAsync("DEO"), await SignedInAsync("Nurse", "tablet"), await SignedInAsync("Doctor"));

    /// <summary>Triaged 10 minutes ago: the patient was last known here then, so later calls count.</summary>
    private async Task<Guid> TriagedAsync(Browser desk, Browser nurse, string zone = "yellow")
    {
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var inputs = zone == "red" ? TriageTests.Inputs(i => i["heartRate"] = 130) : null;
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now.AddMinutes(-10), zone, zone, inputs))).StatusCode);
        return arrival;
    }

    /// <summary>Three calls 3 minutes apart, the last one now, from a device whose clock the server can check (as the app sends).</summary>
    private async Task CallThreeTimesAsync(Browser nurse, Guid arrival, DateTimeOffset? lastAt = null)
    {
        var last = lastAt ?? env.Clock.Now;
        foreach (var minutesAgo in new[] { 6, 3, 0 })
        {
            Assert.Equal(HttpStatusCode.Created, (await CallAsync(nurse, arrival, last.AddMinutes(-minutesAgo))).StatusCode);
        }
    }

    private Task<HttpResponseMessage> CallAsync(Browser nurse, Guid arrival, DateTimeOffset at, bool deviceClock = true) =>
        TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = at }, deviceClock ? env.Clock.Now : null);

    private async Task<int> CountedAsync(Guid arrival) =>
        int.Parse((await env.ScalarAsync($"select unanswered_calls from triage.arrival_state where arrival_id = '{arrival}'"))!);

    private Task OpenFor25HoursAsync(Guid arrival) =>
        Sql.ExecuteAsync(env.Database.Superuser, $"update registration.arrival set arrived_at = arrived_at - interval '25 hours' where id = '{arrival}'");

    private static async Task<JsonElement> DetailAsync(Browser browser, Guid arrival) =>
        await Browser.JsonAsync(await browser.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}", activity: true));

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await Browser.JsonAsync(response)).GetProperty("code").GetString();

    [Fact]
    public async Task Three_unanswered_calls_make_the_patient_presumed_left_with_zone_timer_and_board_unchanged()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        var before = (await BoardItemAsync(nurse, arrival))!.Value;

        await CallAsync(nurse, arrival, env.Clock.Now.AddMinutes(-6));
        var afterOne = (await BoardItemAsync(nurse, arrival))!.Value;
        await CallAsync(nurse, arrival, env.Clock.Now.AddMinutes(-3));
        var third = await CallAsync(nurse, arrival, env.Clock.Now);

        Assert.Equal(1, afterOne.GetProperty("calls").GetInt32());
        Assert.False(afterOne.GetProperty("presumedLeft").GetBoolean());
        var body = await Browser.JsonAsync(third);
        Assert.Equal(3, body.GetProperty("calls").GetInt32());
        Assert.True(body.GetProperty("presumedLeft").GetBoolean());
        var row = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.True(row.GetProperty("presumedLeft").GetBoolean());
        Assert.Equal(3, row.GetProperty("calls").GetInt32());
        Assert.Equal(JsonValueKind.String, row.GetProperty("lastCalledAt").ValueKind);
        Assert.Equal("yellow", row.GetProperty("zone").GetString());
        Assert.Equal("waiting", row.GetProperty("status").GetString());
        Assert.Equal(before.GetProperty("nextRetriageDueAt").GetDateTimeOffset(), row.GetProperty("nextRetriageDueAt").GetDateTimeOffset());
        var calls = (await DetailAsync(nurse, arrival)).GetProperty("calls");
        Assert.Equal(3, calls.GetProperty("unanswered").GetInt32());
        Assert.True(calls.GetProperty("presumedLeft").GetBoolean());
        Assert.True(calls.GetProperty("callable").GetBoolean());
        Assert.Equal("3", await env.ScalarAsync($"select count(*) from triage.patient_call where arrival_id = '{arrival}' and action = 'called'"));
        Assert.Equal("3", await env.ScalarAsync($"select count(*) from platform.outbox where type = 'PatientCalled' and entity_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_call_within_two_minutes_of_the_last_is_kept_but_not_counted()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse, "green");

        await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = env.Clock.Now.AddMinutes(-1) });
        var tap = await Browser.JsonAsync(await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = env.Clock.Now }));

        Assert.Equal(1, tap.GetProperty("calls").GetInt32());
        Assert.Equal("2|1", await env.ScalarAsync(
            $"select (select count(*) from triage.patient_call where arrival_id = '{arrival}') || '|' || unanswered_calls from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_nurse_confirms_left_after_three_calls_and_the_arrival_closes_as_lwbs_with_no_disposition()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        await CallThreeTimesAsync(nurse, arrival);

        var left = await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { });

        Assert.Equal(HttpStatusCode.Created, left.StatusCode);
        Assert.Equal("closed", (await Browser.JsonAsync(left)).GetProperty("status").GetString());
        Assert.Null(await BoardItemAsync(nurse, arrival));
        Assert.Equal("lwbs|Nurse", await env.ScalarAsync($"select kind || '|' || recorded_by_role from triage.ed_exit where arrival_id = '{arrival}'"));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from triage.disposition where arrival_id = '{arrival}'"));
        var detail = await DetailAsync(nurse, arrival);
        Assert.Equal("lwbs", detail.GetProperty("leftEdKind").GetString());
        Assert.False(detail.GetProperty("calls").GetProperty("callable").GetBoolean());
        Assert.Equal("closed|closed", await env.ScalarAsync($"select status || '|' || stage from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from platform.outbox where type = 'LeftEd' and entity_id = '{arrival}'"));
        var again = await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("left_ed_exists", await CodeAsync(again));
    }

    [Fact]
    public async Task Confirming_left_before_three_calls_is_refused_and_the_patient_stays()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = env.Clock.Now });

        var early = await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { });

        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("calls_required", await CodeAsync(early));
        Assert.NotNull(await BoardItemAsync(nurse, arrival));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from triage.ed_exit where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Still_here_puts_the_patient_back_in_the_queue_with_the_same_zone_and_clock()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        var before = (await BoardItemAsync(nurse, arrival))!.Value;
        await CallThreeTimesAsync(nurse, arrival);

        var back = await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "still_here", performedAt = env.Clock.Now });

        Assert.Equal(HttpStatusCode.Created, back.StatusCode);
        var row = (await BoardItemAsync(nurse, arrival))!.Value;
        Assert.Equal(0, row.GetProperty("calls").GetInt32());
        Assert.False(row.GetProperty("presumedLeft").GetBoolean());
        Assert.Equal("yellow", row.GetProperty("zone").GetString());
        Assert.Equal(before.GetProperty("arrivedAt").GetDateTimeOffset(), row.GetProperty("arrivedAt").GetDateTimeOffset());
        Assert.Equal(before.GetProperty("nextRetriageDueAt").GetDateTimeOffset(), row.GetProperty("nextRetriageDueAt").GetDateTimeOffset());
        Assert.Equal("calls_required", await CodeAsync(await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { })));
    }

    [Fact]
    public async Task A_triage_after_calls_means_the_patient_is_here_and_resets_the_count()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse, "green");
        await CallThreeTimesAsync(nurse, arrival);

        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now.AddSeconds(1)));

        Assert.Equal("0", await env.ScalarAsync($"select unanswered_calls from triage.arrival_state where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task An_arrival_open_over_24_hours_can_be_marked_left_without_calls()
    {
        var (desk, nurse, _) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        await OpenFor25HoursAsync(arrival);

        var left = await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { });

        Assert.Equal(HttpStatusCode.Created, left.StatusCode);
        Assert.Null(await BoardItemAsync(nurse, arrival));
        Assert.Equal("lwbs", await env.ScalarAsync($"select kind from triage.ed_exit where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Red_patients_are_never_called_or_marked_left_by_a_nurse()
    {
        var (desk, nurse, _) = await StaffAsync();
        var red = await TriagedAsync(desk, nurse, "red");
        await OpenFor25HoursAsync(red);

        var call = await Post(nurse, $"/api/v1/arrivals/{red}/calls", new { action = "called", performedAt = env.Clock.Now });
        var left = await Post(nurse, $"/api/v1/arrivals/{red}/lwbs", new { });

        Assert.Equal(HttpStatusCode.Conflict, call.StatusCode);
        Assert.Equal("not_callable", await CodeAsync(call));
        Assert.Equal("not_callable", await CodeAsync(left));
        Assert.NotNull(await BoardItemAsync(nurse, red));
        Assert.False((await DetailAsync(nurse, red)).GetProperty("calls").GetProperty("callable").GetBoolean());
    }

    [Fact]
    public async Task Doctor_seen_or_decided_patients_are_the_doctors_to_record()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var seen = await TriagedAsync(desk, nurse);
        await CallThreeTimesAsync(nurse, seen);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(doctor, $"/api/v1/arrivals/{seen}/seen", new { })).StatusCode);
        var decided = await TriagedAsync(desk, nurse);
        await CallThreeTimesAsync(nurse, decided);
        await Post(doctor, $"/api/v1/arrivals/{decided}/disposition", new { kind = "discharged" });

        Assert.Equal("0", await env.ScalarAsync($"select unanswered_calls from triage.arrival_state where arrival_id = '{seen}'"));
        Assert.Equal("doctor_seen", await CodeAsync(await Post(nurse, $"/api/v1/arrivals/{seen}/lwbs", new { })));
        Assert.Equal("doctor_seen", await CodeAsync(await Post(nurse, $"/api/v1/arrivals/{seen}/calls", new { action = "called", performedAt = env.Clock.Now })));
        Assert.Equal("decision_exists", await CodeAsync(await Post(nurse, $"/api/v1/arrivals/{decided}/lwbs", new { })));
    }

    [Fact]
    public async Task Only_a_nurse_or_doctor_calls_or_confirms_and_bad_requests_are_refused()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);

        Assert.Equal(HttpStatusCode.Forbidden, (await Post(desk, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = env.Clock.Now })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(desk, $"/api/v1/arrivals/{arrival}/lwbs", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "shouted", performedAt = env.Clock.Now })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(nurse, $"/api/v1/arrivals/{Guid.CreateVersion7()}/calls", new { action = "called", performedAt = env.Clock.Now })).StatusCode);
        var call = await Post(doctor, $"/api/v1/arrivals/{arrival}/calls", new { action = "called", performedAt = env.Clock.Now });
        Assert.Equal(HttpStatusCode.Created, call.StatusCode);
        Assert.Equal("Doctor", await env.ScalarAsync($"select role from triage.patient_call where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_doctors_note_after_calls_clears_presumed_left_and_still_here_is_never_refused()
    {
        var (desk, nurse, doctor) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        await CallThreeTimesAsync(nurse, arrival);

        Assert.Equal(HttpStatusCode.Created, (await Post(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now.AddSeconds(1), kind = "medical", findings = new { rs = new { nad = true } }, provisionalDiagnosis = "Viral fever" })).StatusCode);

        Assert.Equal(0, await CountedAsync(arrival));
        Assert.False((await BoardItemAsync(nurse, arrival))!.Value.GetProperty("presumedLeft").GetBoolean());
        Assert.False((await DetailAsync(nurse, arrival)).GetProperty("calls").GetProperty("presumedLeft").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, (await Post(nurse, $"/api/v1/arrivals/{arrival}/calls", new { action = "still_here", performedAt = env.Clock.Now })).StatusCode);
    }

    [Fact]
    public async Task Calls_made_before_the_patient_was_last_seen_here_are_never_counted_when_they_sync_late()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        // Re-triaged at now; an offline tablet's 3 calls from 10–4 minutes ago reach the server afterwards.
        await Post(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now));

        await CallThreeTimesAsync(nurse, arrival, env.Clock.Now.AddMinutes(-4));

        Assert.Equal(0, await CountedAsync(arrival));
        Assert.Equal("3", await env.ScalarAsync($"select count(*) from triage.patient_call where arrival_id = '{arrival}' and not counted"));
    }

    [Fact]
    public async Task Back_dated_calls_with_no_device_clock_count_by_when_they_arrive()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);

        foreach (var minutesAgo in new[] { 9, 6, 3 })
        {
            await CallAsync(nurse, arrival, env.Clock.Now.AddMinutes(-minutesAgo), deviceClock: false);
        }

        Assert.Equal(1, await CountedAsync(arrival));
        Assert.Equal("calls_required", await CodeAsync(await Post(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { })));
    }

    [Fact]
    public async Task An_untriaged_patient_is_called_for_triage_not_counted_toward_left()
    {
        var (desk, nurse, _) = await StaffAsync();
        var (arrival, _) = await TriageTests.RegisterAsync(desk);

        var call = await CallAsync(nurse, arrival, env.Clock.Now);

        Assert.Equal("not_triaged", await CodeAsync(call));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.False((await DetailAsync(nurse, arrival)).GetProperty("calls").GetProperty("callable").GetBoolean());
    }

    [Fact]
    public async Task A_back_dated_confirm_is_never_earlier_than_the_last_call()
    {
        var (desk, nurse, _) = await StaffAsync();
        var arrival = await TriagedAsync(desk, nurse);
        await CallThreeTimesAsync(nurse, arrival);

        await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/lwbs", new { performedAt = env.Clock.Now.AddHours(-1) }, env.Clock.Now);

        Assert.Equal("t", await env.ScalarAsync(
            $"select (e.at = s.last_called_at)::text::char from triage.ed_exit e join triage.arrival_state s using (arrival_id) where e.arrival_id = '{arrival}'"));
    }
}
