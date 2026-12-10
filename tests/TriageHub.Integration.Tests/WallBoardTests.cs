using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>
/// U5, the staff wall board (ADR 0019 §10): a paired TV at the nurses' station, read across the room. <c>GET /wall-board</c> is a
/// display-safe projection of the open arrivals: tokens, zones, waits, re-triage timers, "With" and the rules' zone, never a
/// patient's name, complaint or other detail. Paired like the waiting-room display, read with its device credential alone, and
/// the two kinds of screen never read each other's data. Site 1 is shared, so each test looks only at its own arrivals.
/// </summary>
public sealed class WallBoardTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    /// <summary>Every field a wall board item may carry; a new field is a decision, not an accident.</summary>
    private static readonly string[] ItemFields =
        ["token", "zone", "arrivedAt", "waitingMinutes", "timerState", "nextRetriageDueAt", "stage", "status", "withDoctor", "rulesZone", "alert", "decision", "decidedAt"];

    private static readonly string[] PatientWords =
        ["name", "complaint", "age", "sex", "uhid", "phone", "address", "aadhaar", "mark", "relation", "broughtby", "dob", "birth", "arrival", "patient", "reasons", "id", "display", "first", "last"];

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private async Task<Browser> WallBoardAsync(Guid site) => (await env.DeviceBrowserAsync(site, "wall_board")).Browser;

    private static async Task<JsonElement> ReadAsync(Browser wall)
    {
        var response = await wall.GetAsync("/api/v1/wall-board");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static JsonElement[] Items(JsonElement board) => [.. board.GetProperty("items").EnumerateArray().Select(i => i.Clone())];

    private static JsonElement? Item(JsonElement[] items, string token) =>
        items.Where(i => i.GetProperty("token").GetString() == token).Select(i => (JsonElement?)i).FirstOrDefault();

    private static Task TriageAsync(Browser nurse, Guid arrival, DateTimeOffset at, string suggested, string confirmed, int heartRate = 80, string? overrideReason = null) =>
        Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            TriageTests.Triage(at, suggested, confirmed, TriageTests.Inputs(i => i["heartRate"] = heartRate), overrideReason: overrideReason)), HttpStatusCode.Created);

    private static async Task Expect(Task<HttpResponseMessage> request, HttpStatusCode status) => Assert.Equal(status, (await request).StatusCode);

    [Fact]
    public async Task The_payload_has_no_name_complaint_or_other_patient_field_and_no_patient_text()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (arrival, token, name) = await LiveUpdateTests.RegisterAsync(desk);
        await TriageAsync(nurse, arrival, env.Clock.Now, "green", "green", heartRate: 130);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/seen", new { }), HttpStatusCode.NoContent);
        var wall = await WallBoardAsync(SessionEnvironment.Site1);

        var response = await wall.GetAsync("/api/v1/wall-board");
        var raw = await response.Content.ReadAsStringAsync(Cancel);
        var board = JsonDocument.Parse(raw).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["feedVersion", "items"], board.EnumerateObject().Select(p => p.Name).ToArray());
        var items = Items(board);
        Assert.NotNull(Item(items, token));
        Assert.All(items, i => Assert.Equal(ItemFields, i.EnumerateObject().Select(p => p.Name).ToArray()));
        // Whole words of each camelCase name ("stage" is not "age"; "displayName" has "name").
        Assert.All(ItemFields, f => Assert.Empty(Regex.Split(f, "(?=[A-Z])").Select(w => w.ToLowerInvariant()).Intersect(PatientWords)));
        Assert.DoesNotContain(name, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fever", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(arrival.ToString(), raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task It_shows_open_arrivals_of_its_site_with_zone_with_doctor_rules_zone_and_no_signs_of_life()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var now = env.Clock.Now;
        var (red, redToken) = await TriageTests.RegisterAsync(desk);
        var (mismatch, mismatchToken) = await TriageTests.RegisterAsync(desk);
        var (_, untriagedToken) = await TriageTests.RegisterAsync(desk);
        var (closed, closedToken) = await TriageTests.RegisterAsync(desk);
        var dead = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: new { broughtDeadAwaitingDoctor = true }), activity: true);
        var deadToken = (await Browser.JsonAsync(dead)).GetProperty("token").GetString()!;
        await TriageAsync(nurse, red, now.AddMinutes(-20), "red", "red", heartRate: 130);
        // Heart rate 130 is Red on the form; the device suggested Green and the nurse confirmed it.
        await TriageAsync(nurse, mismatch, now, "green", "green", heartRate: 130);
        await TriageAsync(nurse, closed, now, "green", "green");
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{red}/seen", new { }), HttpStatusCode.NoContent);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{closed}/disposition", new { kind = "discharged" }), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{closed}/left-ed", new { }), HttpStatusCode.Created);
        // Decided but not left (ADR 0025 §7): stays on the TV, saying only "admitted".
        var (boarder, boarderToken) = await TriageTests.RegisterAsync(desk);
        await TriageAsync(nurse, boarder, now, "green", "green");
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{boarder}/disposition", new { kind = "admitted_icu" }), HttpStatusCode.Created);

        var items = Items(await ReadAsync(await WallBoardAsync(SessionEnvironment.Site1)));

        Assert.Null(Item(items, closedToken));
        Assert.Equal("admitted", Item(items, boarderToken)!.Value.GetProperty("decision").GetString());
        Assert.Equal("decided", Item(items, boarderToken)!.Value.GetProperty("status").GetString());
        var redItem = Item(items, redToken)!.Value;
        Assert.Equal("red", redItem.GetProperty("zone").GetString());
        Assert.Equal("seen", redItem.GetProperty("stage").GetString());
        Assert.Equal("Test Doctor", redItem.GetProperty("withDoctor").GetString());
        Assert.Equal("overdue", redItem.GetProperty("timerState").GetString());
        var mismatchItem = Item(items, mismatchToken)!.Value;
        Assert.Equal("green", mismatchItem.GetProperty("zone").GetString());
        Assert.Equal("red", mismatchItem.GetProperty("rulesZone").GetString());
        Assert.True(mismatchItem.GetProperty("alert").GetBoolean());
        Assert.False(redItem.GetProperty("alert").GetBoolean());
        Assert.Equal(JsonValueKind.Null, mismatchItem.GetProperty("withDoctor").ValueKind);
        var untriagedItem = Item(items, untriagedToken)!.Value;
        Assert.Equal(JsonValueKind.Null, untriagedItem.GetProperty("zone").ValueKind);
        Assert.Equal(JsonValueKind.Null, untriagedItem.GetProperty("rulesZone").ValueKind);
        Assert.Equal("awaiting_death_confirmation", Item(items, deadToken)!.Value.GetProperty("status").GetString());
        Assert.True(Item(items, untriagedToken)!.Value.GetProperty("waitingMinutes").GetInt32() >= 0);
        // Tokens restart per site, so another site's wall board may show the same token, never the same arrival.
        var other = Items(await ReadAsync(await WallBoardAsync(SessionEnvironment.Site2)));
        Assert.DoesNotContain(other, i => i.GetProperty("token").GetString() == redToken
            && i.GetProperty("arrivedAt").GetDateTimeOffset() == redItem.GetProperty("arrivedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Only_a_paired_wall_board_reads_it_and_it_reads_nothing_else()
    {
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var (display, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "display");
        var (tablet, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "tablet");
        var wall = await WallBoardAsync(SessionEnvironment.Site1);

        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await display.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.NewBrowser().GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await wall.GetAsync("/api/v1/wall-board")).StatusCode);

        // The wall board is not the waiting-room display, and has no staff session.
        Assert.Equal(HttpStatusCode.Forbidden, (await wall.GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await wall.GetAsync("/api/v1/display/changes?since=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wall.GetAsync("/api/v1/changes?since=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wall.GetAsync("/api/v1/board")).StatusCode);
        // The session call tells a paired screen what it is, and names no staff member.
        var screen = await Browser.JsonAsync(await wall.GetAsync("/api/v1/session"));
        Assert.Equal("wall_board", screen.GetProperty("deviceKind").GetString());
        Assert.False(screen.TryGetProperty("staffId", out _));
        Assert.Equal(0, screen.GetProperty("roles").GetArrayLength());
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Forbidden, (await wall.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
    }

    [Fact]
    public async Task A_wall_board_pairs_with_a_code_an_admin_types_like_the_display()
    {
        var (adminBrowser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var admin = await env.NewStaffAsync("Admin", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await adminBrowser.PostAsync("/api/v1/session", new
        {
            userName = SessionEnvironment.UserName(admin),
            password = SessionEnvironment.Password,
            totp = SessionEnvironment.TotpAt(env.Clock.GetUtcNow()),
        })).StatusCode);
        var tv = env.NewBrowser();

        var refused = await tv.PostAsync("/api/v1/display/pairing", new { kind = "tablet" });
        var started = await Browser.JsonAsync(await tv.PostAsync("/api/v1/display/pairing", new { kind = "wall_board" }));
        var id = started.GetProperty("pairingId").GetGuid();
        var secret = started.GetProperty("pollSecret").GetString()!;
        Assert.Equal(HttpStatusCode.NoContent, (await adminBrowser.PostAsync("/api/v1/admin/display-pairings",
            new { code = started.GetProperty("code").GetString(), siteId = SessionEnvironment.Site1, kind = "wall_board", label = "Nurses' station TV" })).StatusCode);
        var collected = await tv.SendAsync(HttpMethod.Get, $"/api/v1/display/pairing/{id}", xsrf: false, tweak: r => r.Headers.Add("X-Pairing-Secret", secret));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, collected.StatusCode);
        Assert.Equal("wall_board", (await Browser.JsonAsync(collected)).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tv.GetAsync("/api/v1/display")).StatusCode);
    }

    [Fact]
    public async Task The_hub_nudges_the_wall_board_with_a_version_only_and_sends_it_no_staff_or_display_change()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var wall = await WallBoardAsync(SessionEnvironment.Site1);
        await using var screen = await Live.ConnectAsync(env.Api, wall);
        await using var board = await Live.ConnectAsync(env.Api, nurse);
        var dispatcher = env.Api.Services.GetRequiredService<OutboxDispatcher>();
        await dispatcher.DispatchBatchAsync(Cancel); // anything left by earlier tests goes out before the marker

        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var marker = board.WaitAsync("change", m => m.GetProperty("entityId").GetGuid() == arrival);
        var since = (await ReadAsync(wall)).GetProperty("feedVersion").GetInt64();
        var nudged = screen.WaitAsync("wallChanged", m => m.GetProperty("version").GetInt64() > since);
        await dispatcher.DispatchBatchAsync(Cancel);
        await marker.WaitAsync(LiveUpdateTests.Timeout, Cancel);
        var nudge = await nudged.WaitAsync(LiveUpdateTests.Timeout, Cancel);

        Assert.Equal(["version"], nudge.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Empty(screen.Received("change"));
        Assert.Empty(screen.Received("displayChanged"));
        Assert.Empty(board.Received("wallChanged"));
    }
}
