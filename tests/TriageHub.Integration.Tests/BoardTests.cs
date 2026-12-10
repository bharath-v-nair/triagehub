using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// <c>GET /board</c> (ADR 0018): every open arrival of the caller's site, nurses and doctors only, not-triaged first then
/// Red, Yellow, Green, and the latest triage's alert. Site 1 is shared, so each test looks only at its own arrivals.
/// </summary>
public sealed class BoardTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static async Task<JsonElement[]> BoardAsync(Browser browser, string query = "")
    {
        var response = await browser.SendAsync(HttpMethod.Get, "/api/v1/board" + query, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        Assert.True(body.GetProperty("feedVersion").GetInt64() >= 0);
        return [.. body.GetProperty("items").EnumerateArray().Select(i => i.Clone())];
    }

    private static JsonElement? Item(JsonElement[] items, Guid arrival) =>
        items.Where(i => i.GetProperty("arrivalId").GetGuid() == arrival).Select(i => (JsonElement?)i).FirstOrDefault();

    private static Task TriageAsync(Browser nurse, Guid arrival, DateTimeOffset at, string suggested, string confirmed, int heartRate = 80, string? overrideReason = null) =>
        Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            TriageTests.Triage(at, suggested, confirmed, TriageTests.Inputs(i => i["heartRate"] = heartRate), overrideReason: overrideReason)), HttpStatusCode.Created);

    private static async Task Expect(Task<HttpResponseMessage> request, HttpStatusCode status) => Assert.Equal(status, (await request).StatusCode);

    [Fact]
    public async Task Nurses_and_doctors_read_the_board_and_other_roles_get_403()
    {
        foreach (var role in new[] { "Nurse", "Doctor" })
        {
            await BoardAsync(await SignedInAsync(role, SessionEnvironment.Site1));
        }

        foreach (var role in new[] { "DEO", "HospitalManager" })
        {
            var browser = await SignedInAsync(role, SessionEnvironment.Site1);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Get, "/api/v1/board", activity: true)).StatusCode);
        }
    }

    [Fact]
    public async Task The_board_shows_only_the_callers_site()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var (arrival, _) = await TriageTests.RegisterAsync(desk);

        Assert.NotNull(Item(await BoardAsync(await SignedInAsync("Doctor", SessionEnvironment.Site1)), arrival));
        Assert.Null(Item(await BoardAsync(await SignedInAsync("Doctor", SessionEnvironment.Site2)), arrival));
    }

    [Fact]
    public async Task Open_arrivals_come_not_triaged_first_then_red_yellow_green_and_closed_ones_leave()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var now = env.Clock.Now;
        var (green, _) = await TriageTests.RegisterAsync(desk);
        var (yellow, _) = await TriageTests.RegisterAsync(desk);
        var (red, redToken) = await TriageTests.RegisterAsync(desk);
        var (untriaged, _) = await TriageTests.RegisterAsync(desk);
        var (closed, _) = await TriageTests.RegisterAsync(desk);
        await TriageAsync(nurse, green, now, "green", "green");
        await TriageAsync(nurse, yellow, now, "green", "yellow", overrideReason: "Looks unwell");
        await TriageAsync(nurse, red, now, "red", "red", heartRate: 130);
        await TriageAsync(nurse, closed, now, "green", "green");
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{red}/seen", new { }), HttpStatusCode.NoContent);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{closed}/disposition", new { kind = "discharged" }), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{closed}/left-ed", new { }), HttpStatusCode.Created);

        var items = await BoardAsync(doctor);

        Guid[] mine = [green, yellow, red, untriaged, closed];
        var order = items.Select(i => i.GetProperty("arrivalId").GetGuid()).Where(mine.Contains).ToArray();
        Assert.Equal([untriaged, red, yellow, green], order);
        var redItem = Item(items, red)!.Value;
        Assert.Equal(redToken, redItem.GetProperty("token").GetString());
        Assert.Equal("seen", redItem.GetProperty("stage").GetString());
        Assert.Equal("fever", redItem.GetProperty("mainComplaint").GetString());
        Assert.Equal("female", redItem.GetProperty("sex").GetString());
        Assert.StartsWith("Test", redItem.GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, redItem.GetProperty("alert").ValueKind);
        var notTriaged = Item(items, untriaged)!.Value;
        Assert.Equal(JsonValueKind.Null, notTriaged.GetProperty("zone").ValueKind);
        Assert.Equal("registered", notTriaged.GetProperty("stage").GetString());
    }

    [Fact]
    public async Task Arrivals_with_no_triage_stay_and_the_timer_matches_the_retriage_list()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var deadResponse = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals",
            RegistrationTests.Register(more: new { broughtDeadAwaitingDoctor = true }), activity: true);
        Assert.Equal(HttpStatusCode.Created, deadResponse.StatusCode);
        var broughtDead = (await Browser.JsonAsync(deadResponse)).GetProperty("arrivalId").GetGuid();
        var (seenFirst, _) = await TriageTests.RegisterAsync(desk);
        var (overdue, _) = await TriageTests.RegisterAsync(desk);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{seenFirst}/seen", new { }), HttpStatusCode.NoContent);
        // Red re-triage is due 15 minutes after the triage, so this one is overdue now.
        await TriageAsync(nurse, overdue, env.Clock.Now.AddMinutes(-20), "red", "red", heartRate: 130);

        var items = await BoardAsync(doctor);

        Assert.Equal("registered", Item(items, broughtDead)!.Value.GetProperty("stage").GetString());
        var seen = Item(items, seenFirst)!.Value;
        Assert.Equal("seen", seen.GetProperty("stage").GetString());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("zone").ValueKind);
        Assert.Equal("on_time", seen.GetProperty("timerState").GetString());
        var retriage = await Browser.JsonAsync(await doctor.SendAsync(HttpMethod.Get, "/api/v1/board/retriage", activity: true));
        var listed = retriage.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("arrivalId").GetGuid() == overdue);
        Assert.Equal(listed.GetProperty("timerState").GetString(), Item(items, overdue)!.Value.GetProperty("timerState").GetString());
        Assert.Equal("overdue", listed.GetProperty("timerState").GetString());

        // The due time comes with every board item, so a tablet keeps counting offline (review S12); none before triage.
        Assert.Equal(listed.GetProperty("nextRetriageDueAt").GetDateTimeOffset(),
            Item(items, overdue)!.Value.GetProperty("nextRetriageDueAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("nextRetriageDueAt").ValueKind);
        // The desk's "no signs of life" flag reaches the nurse list (ADR 0019 §12).
        Assert.Equal("awaiting_death_confirmation", Item(items, broughtDead)!.Value.GetProperty("status").GetString());
        Assert.Equal("waiting", Item(items, overdue)!.Value.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_zone_filter_keeps_arrivals_with_no_zone_and_rejects_an_unknown_zone()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (green, _) = await TriageTests.RegisterAsync(desk);
        var (red, _) = await TriageTests.RegisterAsync(desk);
        var (untriaged, _) = await TriageTests.RegisterAsync(desk);
        await TriageAsync(nurse, green, env.Clock.Now, "green", "green");
        await TriageAsync(nurse, red, env.Clock.Now, "red", "red", heartRate: 130);

        var items = await BoardAsync(doctor, "?zone=green");

        Assert.NotNull(Item(items, green));
        Assert.NotNull(Item(items, untriaged));
        Assert.Null(Item(items, red));
        Assert.Equal(HttpStatusCode.BadRequest, (await doctor.SendAsync(HttpMethod.Get, "/api/v1/board?zone=purple", activity: true)).StatusCode);
    }

    [Fact]
    public async Task A_more_urgent_server_result_shows_as_the_items_alert_until_a_newer_triage()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var now = env.Clock.Now;

        // Heart rate 130 is Red on the form; the device suggested Green and the nurse confirmed it.
        await TriageAsync(nurse, arrival, now.AddMinutes(-2), "green", "green", heartRate: 130);

        var item = Item(await BoardAsync(doctor), arrival)!.Value;
        Assert.Equal("green", item.GetProperty("zone").GetString());
        var alert = item.GetProperty("alert");
        Assert.Equal("red", alert.GetProperty("serverZone").GetString());
        Assert.Equal("green", alert.GetProperty("confirmedZone").GetString());
        Assert.Contains("more_urgent", alert.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Contains("mismatch", alert.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.NotEqual(Guid.Empty, alert.GetProperty("triageId").GetGuid());

        await TriageAsync(nurse, arrival, now, "red", "red", heartRate: 130);
        var after = Item(await BoardAsync(doctor), arrival)!.Value;
        Assert.Equal("red", after.GetProperty("zone").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("alert").ValueKind);
    }

    [Fact]
    public async Task An_unmatched_stub_triage_alert_carries_the_slip_token()
    {
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var stub = Guid.CreateVersion7();
        var token = $"Z{Random.Shared.Next(100, 999)}";

        await Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{stub}/triages",
            TriageTests.Triage(env.Clock.Now, "red", "red", TriageTests.Inputs(i => i["heartRate"] = 130), stubToken: token)), HttpStatusCode.Created);

        var payload = await Sql.ScalarAsync<string>(env.Database.Superuser,
            $"select payload::text from platform.outbox where type = 'TriageAlert' and entity_id = '{stub}'");
        Assert.Equal(token, JsonDocument.Parse(payload).RootElement.GetProperty("stubToken").GetString());
    }
}
