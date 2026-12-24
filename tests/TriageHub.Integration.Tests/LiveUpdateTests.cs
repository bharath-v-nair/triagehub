using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step 1.6b: the typed change feed per audience, the dispatcher's push to the live hub after commit, hub groups from
/// claims, the display's device-only catch-up by version (review S4, hazard H18), hub connections closed on sign-out,
/// device revocation and idle expiry (review S5), and the re-triage due checker. Every wait is on a signal with a timeout,
/// never a fixed sleep; every test makes its own devices, staff and arrivals.
/// </summary>
public sealed class LiveUpdateTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly string[] DisplayFields = ["version", "token", "zone", "state"];

    private static readonly string[] IdentifyingWords = ["name", "uhid", "phone", "address", "aadhaar", "mark", "relation", "broughtby", "dob", "birth"];

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    private Task<Browser> StaffAsync(string role, Guid site, ApiFactory? api = null) => StaffAsync(env, role, site, api);

    internal static async Task<Browser> StaffAsync(SessionEnvironment env, string role, Guid site, ApiFactory? api = null)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, role == "DEO" ? "desk" : "tablet", api);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private async Task<(Browser Browser, Guid DeviceId)> DisplayAsync(Guid site, ApiFactory? api = null) => await env.DeviceBrowserAsync(site, "display", api);

    internal static async Task<(Guid Id, string Token, string Name)> RegisterAsync(Browser desk)
    {
        var name = $"Synthetic{Guid.NewGuid():N}"[..16];
        var response = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(newPatient: RegistrationTests.Known(name)), activity: true);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        return (body.GetProperty("arrivalId").GetGuid(), body.GetProperty("token").GetString()!, name);
    }

    internal static async Task TriageAsync(Browser nurse, Guid arrivalId, DateTimeOffset at, string zone = "yellow")
    {
        var inputs = JsonNode.Parse("""
            {"ageMonths": 360, "sex": "male", "pregnancy": null, "airway": "patent", "stridor": false, "respiratoryRate": 16, "spo2": 98,
             "heartRate": 80, "systolicBp": 120, "diastolicBp": 80, "avpu": "alert", "gcs": 15, "cervicalSpineInjury": false,
             "singleBreathCount": null, "grbsMgDl": null, "fetalHeartRate": null, "burnBsaPercent": null, "fallStairs": null,
             "fallHeightMultiple": null, "complaints": ["fever"], "injuries": [], "mechanism": [], "temperatureC": 38.4}
            """);
        var response = await nurse.SendAsync(HttpMethod.Post, $"/api/v1/arrivals/{arrivalId}/triages", new
        {
            performedAt = at,
            ruleVersionId = TriageTests.RuleV1,
            inputs,
            suggestedZone = "green",
            firedRules = Array.Empty<string>(),
            confirmedZone = zone,
            overrideReason = zone == "green" ? null : "Looks unwell",
        }, activity: true);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private Task<int?> DispatchAsync(ApiFactory? api = null) => (api ?? env.Api).Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Cancel);

    private static async Task<long> FeedVersionAsync(Browser display) =>
        (await Browser.JsonAsync(await display.GetAsync("/api/v1/display"))).GetProperty("feedVersion").GetInt64();

    // --- the push after commit (N8 is timed in LiveUpdateDelayTests) ---

    [Fact]
    public async Task A_change_is_pushed_only_once_its_feed_row_is_committed()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        await using var board = await Live.ConnectAsync(env.Api, nurse);
        var (arrivalId, _, _) = await RegisterAsync(desk);
        var pushed = board.WaitAsync("change", m => m.GetProperty("entityId").GetGuid() == arrivalId && m.GetProperty("type").GetString() == "ArrivalRegistered");

        await DispatchAsync();
        var message = await pushed.WaitAsync(Timeout, Cancel);

        var version = message.GetProperty("version").GetInt64();
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from platform.change_feed where site_id = '{SessionEnvironment.Site1}' and version = {version} and entity_id = '{arrivalId}'"));
        Assert.True(message.GetProperty("data").GetProperty("token").GetString()!.Length > 0);
    }

    // --- display payloads (S4, H18) ---

    [Fact]
    public void Change_types_have_no_identifying_fields()
    {
        var types = Changes.StaffTypes.Values.Append(typeof(DisplayChange)).Append(typeof(StaffChange)).Append(typeof(DisplayTokenChanged)).ToArray();
        Assert.Contains(typeof(DisplayChange), types);
        foreach (var type in types)
        {
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.DoesNotContain(IdentifyingWords, word => property.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
            }
        }

        Assert.Equal(DisplayFields, typeof(DisplayChange).GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToArray());
    }

    [Fact]
    public async Task Display_payloads_carry_only_token_zone_and_state_on_the_hub_and_in_catch_up()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        var since = await FeedVersionAsync(display);
        await using var screen = await Live.ConnectAsync(env.Api, display);
        var (arrivalId, token, name) = await RegisterAsync(desk);
        await TriageAsync(nurse, arrivalId, env.Clock.GetUtcNow(), "green");
        var pushed = screen.WaitAsync("displayChanged", m => m.GetProperty("token").GetString() == token && m.GetProperty("zone").GetString() == "green");

        await DispatchAsync();
        var hubMessage = await pushed.WaitAsync(Timeout, Cancel);
        var catchUp = await display.GetAsync($"/api/v1/display/changes?since={since}");
        var raw = await catchUp.Content.ReadAsStringAsync(Cancel);

        Assert.Equal(DisplayFields, hubMessage.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(HttpStatusCode.OK, catchUp.StatusCode);
        var items = JsonDocument.Parse(raw).RootElement.GetProperty("changes").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("token").GetString() == token && i.GetProperty("state").GetString() == "waiting" && i.GetProperty("zone").ValueKind == JsonValueKind.Null);
        Assert.All(items, i => Assert.Equal(DisplayFields, i.EnumerateObject().Select(p => p.Name).ToArray()));
        Assert.DoesNotContain(name, raw);
        Assert.DoesNotContain(arrivalId.ToString(), raw);
        Assert.DoesNotContain(name, hubMessage.GetRawText());
        Assert.DoesNotContain(name, await (await display.GetAsync("/api/v1/display")).Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task The_display_shows_no_red_queue_and_drops_a_token_once_seen_by_a_doctor()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var doctor = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        var since = await FeedVersionAsync(display);
        var (red, redToken, _) = await RegisterAsync(desk);
        var (seen, seenToken, _) = await RegisterAsync(desk);
        await TriageAsync(nurse, red, env.Clock.GetUtcNow(), "red");
        await TriageAsync(nurse, seen, env.Clock.GetUtcNow(), "green");
        Assert.Equal(HttpStatusCode.NoContent, (await doctor.SendAsync(HttpMethod.Post, $"/api/v1/arrivals/{seen}/seen", new { }, activity: true)).StatusCode);
        await DispatchAsync();

        var changes = (await Browser.JsonAsync(await display.GetAsync($"/api/v1/display/changes?since={since}"))).GetProperty("changes").EnumerateArray().ToList();
        var snapshot = await Browser.JsonAsync(await display.GetAsync("/api/v1/display"));

        var lastRed = changes.Last(c => c.GetProperty("token").GetString() == redToken);
        Assert.Equal("with_doctor", lastRed.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, lastRed.GetProperty("zone").ValueKind);
        Assert.DoesNotContain(changes, c => c.GetProperty("zone").GetString() == "red");
        Assert.Equal("with_doctor", changes.Last(c => c.GetProperty("token").GetString() == seenToken).GetProperty("state").GetString());
        Assert.DoesNotContain(snapshot.GetProperty("queues").EnumerateArray(), q => q.GetProperty("zone").GetString() == "red");
        Assert.Contains(redToken, snapshot.GetProperty("withDoctor").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task The_display_catches_up_by_version_with_no_gap_or_repeat_and_reloads_when_too_far_behind()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        var since = await FeedVersionAsync(display);
        var first = await RegisterAsync(desk);
        await DispatchAsync();

        var page1 = await Browser.JsonAsync(await display.GetAsync($"/api/v1/display/changes?since={since}"));
        var second = await RegisterAsync(desk);
        await DispatchAsync();
        var mark = page1.GetProperty("feedVersion").GetInt64();
        var page2 = await Browser.JsonAsync(await display.GetAsync($"/api/v1/display/changes?since={mark}"));
        var end = page2.GetProperty("feedVersion").GetInt64();
        var page3 = await Browser.JsonAsync(await display.GetAsync($"/api/v1/display/changes?since={end}"));
        var ahead = await display.GetAsync($"/api/v1/display/changes?since={end + 1000}");

        var tokens1 = page1.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("token").GetString()).ToList();
        var versions = page1.GetProperty("changes").EnumerateArray().Concat(page2.GetProperty("changes").EnumerateArray()).Select(c => c.GetProperty("version").GetInt64()).ToList();
        Assert.Contains(first.Token, tokens1);
        Assert.DoesNotContain(second.Token, tokens1);
        Assert.Contains(second.Token, page2.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("token").GetString()));
        Assert.Equal(versions.Order().Distinct(), versions);
        Assert.All(versions, v => Assert.InRange(v, since + 1, end));
        Assert.Empty(page3.GetProperty("changes").EnumerateArray());
        Assert.Equal(end, page3.GetProperty("feedVersion").GetInt64());
        Assert.Equal(HttpStatusCode.Gone, ahead.StatusCode);
    }

    // --- staff feed, audiences and site isolation ---

    [Fact]
    public async Task The_staff_feed_is_typed_has_no_display_rows_and_stays_inside_the_site()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var other = await StaffAsync("Nurse", SessionEnvironment.Site2);
        var (arrivalId, _, name) = await RegisterAsync(desk);
        await TriageAsync(nurse, arrivalId, env.Clock.GetUtcNow());
        await DispatchAsync();

        var mine = await Browser.JsonAsync(await nurse.GetAsync("/api/v1/changes?since=0"));
        var theirs = await other.GetAsync("/api/v1/changes?since=0");
        var theirsText = await theirs.Content.ReadAsStringAsync(Cancel);

        var changes = mine.GetProperty("changes").EnumerateArray().Where(c => c.GetProperty("entityId").GetGuid() == arrivalId).ToList();
        Assert.Equal(["ArrivalRegistered", "TriageRecorded"], changes.Select(c => c.GetProperty("type").GetString()).Take(2));
        Assert.All(changes, c => Assert.Equal("arrival", c.GetProperty("entity").GetString()));
        Assert.Equal("yellow", changes[1].GetProperty("data").GetProperty("zone").GetString());
        Assert.DoesNotContain(mine.GetProperty("changes").EnumerateArray(), c => c.GetProperty("type").GetString() == Changes.DisplayType);
        Assert.DoesNotContain(name, mine.GetRawText());
        Assert.Equal(HttpStatusCode.OK, theirs.StatusCode);
        Assert.DoesNotContain(arrivalId.ToString(), theirsText);
    }

    [Fact]
    public async Task Display_endpoints_take_a_display_credential_only_and_a_display_gets_no_staff_endpoint()
    {
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        var (tablet, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);

        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.GetAsync("/api/v1/display/changes?since=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.NewBrowser().GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await display.GetAsync("/api/v1/changes?since=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await display.GetAsync("/api/v1/board/retriage")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await display.GetAsync("/api/v1/display")).StatusCode);
    }

    [Fact]
    public async Task Hub_groups_come_from_claims_so_a_display_gets_no_board_change_and_another_site_gets_nothing()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse2 = await StaffAsync("Nurse", SessionEnvironment.Site2);
        var desk2 = await StaffAsync("DEO", SessionEnvironment.Site2);
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        await using var screen = await Live.ConnectAsync(env.Api, display);
        await using var otherBoard = await Live.ConnectAsync(env.Api, nurse2);
        await DispatchAsync(); // anything left by earlier tests goes out before the markers

        var (site1Arrival, site1Token, _) = await RegisterAsync(desk);
        var (site2Arrival, _, _) = await RegisterAsync(desk2);
        var displayMarker = screen.WaitAsync("displayChanged", m => m.GetProperty("token").GetString() == site1Token);
        var otherMarker = otherBoard.WaitAsync("change", m => m.GetProperty("entityId").GetGuid() == site2Arrival);
        await DispatchAsync();
        await displayMarker.WaitAsync(Timeout, Cancel);
        await otherMarker.WaitAsync(Timeout, Cancel);

        // Each connection receives in send order, and the site-1 board change was sent before both markers.
        Assert.Empty(screen.Received("change"));
        Assert.DoesNotContain(otherBoard.Received("change"), m => m.GetProperty("entityId").GetGuid() == site1Arrival);
        Assert.Empty(otherBoard.Received("displayChanged"));
        await Assert.ThrowsAsync<HubException>(() => screen.Connection.InvokeAsync("AddToGroupAsync", "site:x:board", Cancel));
    }

    // --- S5: open connections end with the session or the device ---

    [Fact]
    public async Task Signing_out_closes_the_sessions_hub_connection_at_once()
    {
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        await using var board = await Live.ConnectAsync(env.Api, nurse);

        Assert.Equal(HttpStatusCode.NoContent, (await nurse.SendAsync(HttpMethod.Delete, "/api/v1/session", activity: true)).StatusCode);

        await board.Closed.WaitAsync(Timeout, Cancel);
    }

    [Fact]
    public async Task Revoking_a_device_closes_its_connections_and_a_reconnect_is_refused()
    {
        var (admin, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk");
        Assert.Equal(HttpStatusCode.Created, (await admin.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Admin", SessionEnvironment.Site1)))).StatusCode);
        var (display, displayId) = await DisplayAsync(SessionEnvironment.Site1);
        var (otherDisplay, otherId) = await DisplayAsync(SessionEnvironment.Site2);
        await using var screen = await Live.ConnectAsync(env.Api, display);

        var mixedId = await env.NewStaffAsync("Admin", SessionEnvironment.Site1, SessionEnvironment.TotpSecret);
        await Sql.ExecuteAsync(env.Database.Superuser, $"insert into identity.staff_role (id, staff_id, role, site_id, valid_from) values ('{Guid.CreateVersion7()}', '{mixedId}', 'Coordinator', null, '2026-01-01+05:30')");
        var (mixed, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        Assert.Equal(HttpStatusCode.Created, (await mixed.SignInAsync(SessionEnvironment.UserName(mixedId), totp: SessionEnvironment.TotpAt(env.Clock.GetUtcNow()))).StatusCode);
        var mixedCrossSite = await mixed.PostAsync($"/api/v1/admin/devices/{otherId}/revoke"); // a site Admin with a central non-admin role
        var crossSite = await admin.PostAsync($"/api/v1/admin/devices/{otherId}/revoke");
        var revoked = await admin.PostAsync($"/api/v1/admin/devices/{displayId}/revoke");
        await screen.Closed.WaitAsync(Timeout, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, crossSite.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, mixedCrossSite.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await display.SendAsync(HttpMethod.Post, "/api/v1/hubs/live/negotiate?negotiateVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherDisplay.GetAsync("/api/v1/display")).StatusCode);
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'device.revoked' and entity_id = '{displayId}'"));
    }

    [Fact]
    public async Task The_watcher_closes_a_display_revoked_outside_the_api_and_a_session_after_15_idle_minutes()
    {
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var (display, displayId) = await DisplayAsync(SessionEnvironment.Site1);
        var (keptDisplay, _) = await DisplayAsync(SessionEnvironment.Site1);
        await using var board = await Live.ConnectAsync(env.Api, nurse);
        await using var screen = await Live.ConnectAsync(env.Api, display);
        await using var kept = await Live.ConnectAsync(env.Api, keptDisplay);
        var watcher = env.Api.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<TriageHub.Api.LiveConnectionWatcher>().Single();

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set revoked_at = now() where id = '{displayId}'");
        env.Clock.Now = env.Clock.GetUtcNow().AddMinutes(16);
        await watcher.CheckOnceAsync(Cancel);

        await screen.Closed.WaitAsync(Timeout, Cancel);
        await board.Closed.WaitAsync(Timeout, Cancel);
        Assert.False(kept.Closed.IsCompleted); // a display has no staff session, so no idle limit
    }

    // --- re-triage due checker ---

    [Fact]
    public async Task The_retriage_checker_emits_once_per_due_time_and_fails_safe_on_odd_due_times()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var checker = env.Api.Services.GetRequiredService<TriageHub.Modules.Triage.Contracts.IRetriageDueChecker>();
        var now = env.Clock.GetUtcNow();
        var (green, _, _) = await RegisterAsync(desk);
        var (missing, _, _) = await RegisterAsync(desk);
        var (far, _, _) = await RegisterAsync(desk);
        await TriageAsync(nurse, green, now, "green"); // due in 60 minutes
        await TriageAsync(nurse, missing, now, "green");
        await TriageAsync(nurse, far, now, "green");
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            update triage.arrival_state set next_retriage_due_at = null where arrival_id = '{missing}';
            update triage.arrival_state set next_retriage_due_at = '{now.AddHours(10):O}' where arrival_id = '{far}';
            """);
        Task<long> Count(Guid id) => Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from platform.outbox where type = 'RetriageDue' and entity_id = '{id}'");

        await checker.CheckOnceAsync(Cancel);
        Assert.Equal(0, await Count(green));
        Assert.Equal(1, await Count(missing)); // no due time: due now
        Assert.Equal(0, await Count(far));
        var listed = await RetriageListAsync(nurse);
        Assert.Contains(missing, listed); // the list uses the same fail-safe due time
        Assert.DoesNotContain(far, listed);

        env.Clock.Now = now.AddMinutes(56); // inside the 5-minute window before the 60-minute due time
        await checker.CheckOnceAsync(Cancel);
        await checker.CheckOnceAsync(Cancel);

        Assert.Equal(1, await Count(green));
        Assert.Equal(1, await Count(missing));
        Assert.Equal(1, await Count(far)); // never later than the longest interval after the triage
        Assert.Contains(far, await RetriageListAsync(await StaffAsync("Nurse", SessionEnvironment.Site1)));
        Assert.Equal("due_soon", await env.ScalarAsync($"select payload->>'timerState' from platform.outbox where type = 'RetriageDue' and entity_id = '{green}'"));
    }

    private static async Task<List<Guid>> RetriageListAsync(Browser nurse) =>
        [.. (await Browser.JsonAsync(await nurse.GetAsync("/api/v1/board/retriage"))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("arrivalId").GetGuid())];

    [Fact]
    public async Task A_closed_arrival_gets_no_retriage_reminder_and_does_not_come_back_on_a_display_reload()
    {
        var desk = await StaffAsync("DEO", SessionEnvironment.Site1);
        var nurse = await StaffAsync("Nurse", SessionEnvironment.Site1);
        var doctor = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var checker = env.Api.Services.GetRequiredService<TriageHub.Modules.Triage.Contracts.IRetriageDueChecker>();
        var (display, _) = await DisplayAsync(SessionEnvironment.Site1);
        var (arrivalId, token, _) = await RegisterAsync(desk);
        await TriageAsync(nurse, arrivalId, env.Clock.GetUtcNow().AddMinutes(-120), "green");
        Assert.Equal(HttpStatusCode.Created, (await doctor.SendAsync(HttpMethod.Post, $"/api/v1/arrivals/{arrivalId}/disposition", new { kind = "discharged" }, activity: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await nurse.SendAsync(HttpMethod.Post, $"/api/v1/arrivals/{arrivalId}/left-ed", new { }, activity: true)).StatusCode);

        await checker.CheckOnceAsync(Cancel);

        Assert.Equal(0L, await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) from platform.outbox where type = 'RetriageDue' and entity_id = '{arrivalId}'"));
        var snapshot = await Browser.JsonAsync(await display.GetAsync("/api/v1/display"));
        Assert.DoesNotContain($"\"{token}\"", snapshot.GetRawText());
    }
}

/// <summary>A SignalR client on the in-memory test server, holding the browser's cookies and XSRF header, recording what it receives.</summary>
internal sealed class Live : IAsyncDisposable
{
    private readonly List<(string Method, JsonElement Message)> _received = [];
    private readonly List<(string Method, Func<JsonElement, bool> Match, TaskCompletionSource<JsonElement> Signal)> _waiters = [];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Live(HubConnection connection) => Connection = connection;

    public HubConnection Connection { get; }

    public Task Closed => _closed.Task;

    public static async Task<Live> ConnectAsync(ApiFactory api, Browser browser)
    {
        if (browser.Cookie(Browser.XsrfCookie) is null)
        {
            await browser.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false);
        }

        var cookies = string.Join("; ", new[] { Browser.DeviceCookie, Browser.SessionCookie, Browser.XsrfCookie }
            .Where(n => browser.Cookie(n) is not null).Select(n => $"{n}={browser.Cookie(n)}"));
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(api.Server.BaseAddress, "/api/v1/hubs/live"), options =>
            {
                options.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.Headers["Cookie"] = cookies;
                options.Headers["X-XSRF-TOKEN"] = browser.Cookie(Browser.XsrfCookie)!;
            })
            .Build();
        var live = new Live(connection);
        connection.On<JsonElement>("change", m => live.Receive("change", m));
        connection.On<JsonElement>("displayChanged", m => live.Receive("displayChanged", m));
        connection.On<JsonElement>("wallChanged", m => live.Receive("wallChanged", m));
        connection.Closed += _ =>
        {
            live._closed.TrySetResult();
            return Task.CompletedTask;
        };
        await connection.StartAsync(TestContext.Current.CancellationToken);
        return live;
    }

    /// <summary>Completes with the first message (already received or still to come) that matches.</summary>
    public Task<JsonElement> WaitAsync(string method, Func<JsonElement, bool> match)
    {
        lock (_received)
        {
            foreach (var (m, message) in _received)
            {
                if (m == method && match(message))
                {
                    return Task.FromResult(message);
                }
            }

            var signal = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((method, match, signal));
            return signal.Task;
        }
    }

    public IReadOnlyList<JsonElement> Received(string method)
    {
        lock (_received)
        {
            return [.. _received.Where(r => r.Method == method).Select(r => r.Message)];
        }
    }

    public ValueTask DisposeAsync() => Connection.DisposeAsync();

    private void Receive(string method, JsonElement message)
    {
        lock (_received)
        {
            _received.Add((method, message.Clone()));
            foreach (var waiter in _waiters.Where(w => w.Method == method && w.Match(message)).ToList())
            {
                waiter.Signal.TrySetResult(message.Clone());
                _waiters.Remove(waiter);
            }
        }
    }
}

/// <summary>
/// N8 measured on the server: a confirmed triage reaches a connected board and display within 2 s, through the real
/// background dispatcher, woken by the commit, with the poll as the safety net. Its own database, because that dispatcher holds
/// the lease the other tests' manual one needs.
/// </summary>
public sealed class LiveUpdateDelayTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The dispatcher of the test before this one is gone, but its lease would still run for up to 30 seconds.</summary>
    private Task FreeTheLeaseAsync() => Sql.ExecuteAsync(env.Database.Superuser, "delete from platform.dispatcher_lease");

    [Fact]
    public async Task A_commit_on_one_instance_wakes_the_dispatcher_of_another_without_waiting_for_the_poll()
    {
        await FreeTheLeaseAsync();
        Dictionary<string, string?> slowPoll = new() { ["Outbox:Enabled"] = "true", ["Outbox:PollSeconds"] = "20" };
        await using var leader = env.Create(slowPoll);
        var watcher = await LiveUpdateTests.StaffAsync(env, "Nurse", SessionEnvironment.Site1, leader);
        await using var board = await Live.ConnectAsync(leader, watcher);
        // Until the first instance has dispatched something, either could take the lease.
        await RegisteredOnBoardAsync(board, await LiveUpdateTests.StaffAsync(env, "DEO", SessionEnvironment.Site1, leader));

        await using var other = env.Create(slowPoll);
        var desk = await LiveUpdateTests.StaffAsync(env, "DEO", SessionEnvironment.Site1, other);
        await RegisteredOnBoardAsync(board, desk); // untimed: start-up cost of the second instance
        for (var round = 0; round < 3; round++)
        {
            var clock = Stopwatch.StartNew();
            await RegisteredOnBoardAsync(board, desk);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"round {round} took {clock.Elapsed}; the poll is every 20 s");
        }
    }

    private async Task RegisteredOnBoardAsync(Live board, Browser desk)
    {
        var (arrivalId, _, _) = await LiveUpdateTests.RegisterAsync(desk);
        await board.WaitAsync("change", m => m.GetProperty("entityId").GetGuid() == arrivalId).WaitAsync(TimeSpan.FromSeconds(40), Cancel);
    }

    [Fact]
    public async Task When_the_listening_connection_is_lost_the_poll_still_delivers()
    {
        await FreeTheLeaseAsync();
        await using var api = env.Create(new() { ["Outbox:Enabled"] = "true" });
        var desk = await LiveUpdateTests.StaffAsync(env, "DEO", SessionEnvironment.Site1, api);
        await using var board = await Live.ConnectAsync(api, desk);
        const string Listening = "from pg_stat_activity where datname = current_database() and query ilike 'listen %'";
        for (var tries = 0; await Sql.ScalarAsync<long>(env.Database.Superuser, $"select count(*) {Listening}") == 0; tries++)
        {
            Assert.True(tries < 100, "no connection listens");
            await Task.Delay(100, Cancel);
        }

        Assert.True(await Sql.ScalarAsync<bool>(env.Database.Superuser, $"select bool_and(pg_terminate_backend(pid)) {Listening}"));
        var (arrivalId, _, _) = await LiveUpdateTests.RegisterAsync(desk);

        await board.WaitAsync("change", m => m.GetProperty("entityId").GetGuid() == arrivalId).WaitAsync(LiveUpdateTests.Timeout, Cancel);
    }

    [Fact]
    public async Task A_confirmed_triage_reaches_the_board_and_the_display_within_2_seconds()
    {
        await FreeTheLeaseAsync();
        await using var api = env.Create(new() { ["Outbox:Enabled"] = "true" });
        var desk = await LiveUpdateTests.StaffAsync(env, "DEO", SessionEnvironment.Site1, api);
        var nurse = await LiveUpdateTests.StaffAsync(env, "Nurse", SessionEnvironment.Site1, api);
        var (display, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "display", api);
        var (arrivalId, token, _) = await LiveUpdateTests.RegisterAsync(desk);
        await using var board = await Live.ConnectAsync(api, nurse);
        await using var screen = await Live.ConnectAsync(api, display);
        var (warmUp, _, _) = await LiveUpdateTests.RegisterAsync(desk); // one untimed round first, so start-up cost is not counted
        var warmedUp = board.WaitAsync("change", m => m.GetProperty("type").GetString() == "TriageRecorded" && m.GetProperty("entityId").GetGuid() == warmUp);
        await LiveUpdateTests.TriageAsync(nurse, warmUp, env.Clock.GetUtcNow());
        await warmedUp.WaitAsync(LiveUpdateTests.Timeout, TestContext.Current.CancellationToken);
        var change = board.WaitAsync("change", m => m.GetProperty("type").GetString() == "TriageRecorded" && m.GetProperty("entityId").GetGuid() == arrivalId);
        var shown = screen.WaitAsync("displayChanged", m => m.GetProperty("token").GetString() == token && m.GetProperty("zone").GetString() == "yellow");

        var clock = Stopwatch.StartNew();
        await LiveUpdateTests.TriageAsync(nurse, arrivalId, env.Clock.GetUtcNow());
        var message = await change.WaitAsync(LiveUpdateTests.Timeout, TestContext.Current.CancellationToken);
        var boardDelay = clock.Elapsed;
        await shown.WaitAsync(LiveUpdateTests.Timeout, TestContext.Current.CancellationToken);
        var displayDelay = clock.Elapsed;

        Assert.True(boardDelay < TimeSpan.FromSeconds(2), $"board update took {boardDelay}");
        Assert.True(displayDelay < TimeSpan.FromSeconds(2), $"display update took {displayDelay}");
        Assert.Equal("yellow", message.GetProperty("data").GetProperty("zone").GetString());
        Assert.True(message.GetProperty("version").GetInt64() > 0);
    }
}
