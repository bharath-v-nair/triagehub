using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// S7 live ops (step 1.11): devices report their unsent commands on every call (<c>X-Sync-Backlog</c>,
/// <c>X-Sync-Oldest-Age</c>), and the ops view raises the N33 alert when the oldest unsent command on any device is
/// 10 minutes old (ADR 0015 B6, hazard H19). Each test owns its devices and staff; the N33 tests run on their own clock.
/// </summary>
public sealed class OpsTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Guid Site1 = SessionEnvironment.Site1;
    private static readonly Guid Site2 = SessionEnvironment.Site2;

    private static Action<HttpRequestMessage> Report(string backlog, string? oldestAgeSeconds = null, string? storage = null) => request =>
    {
        request.Headers.Add("X-Sync-Backlog", backlog);
        if (oldestAgeSeconds is not null)
        {
            request.Headers.Add("X-Sync-Oldest-Age", oldestAgeSeconds);
        }

        if (storage is not null)
        {
            request.Headers.Add("X-Storage-Persisted", storage);
        }
    };

    private async Task<Browser> CentralAsync(string role, ApiFactory api, TestClock clock)
    {
        var (browser, _) = await env.DeviceBrowserAsync(Site1, "laptop", api);
        var staff = await env.NewStaffAsync(role, null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/session", new
        {
            userName = SessionEnvironment.UserName(staff),
            password = SessionEnvironment.Password,
            totp = SessionEnvironment.TotpAt(clock.GetUtcNow()),
        })).StatusCode);
        return browser;
    }

    private async Task<Browser> SignedInAsync(string role, Guid site, ApiFactory? api = null, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind, api);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static async Task<JsonElement> GetOkAsync(Browser browser, string path)
    {
        var response = await browser.SendAsync(HttpMethod.Get, path, xsrf: false, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Browser.JsonAsync(response)).Clone();
    }

    private static JsonElement? Device(JsonElement devices, Guid id) =>
        devices.EnumerateArray().Where(d => d.GetProperty("deviceId").GetGuid() == id).Select(d => (JsonElement?)d).FirstOrDefault();

    private static JsonElement? Alert(JsonElement summary, Guid deviceId) =>
        summary.GetProperty("alerts").EnumerateArray().Where(a => a.GetProperty("deviceId").GetGuid() == deviceId).Select(a => (JsonElement?)a).FirstOrDefault();

    [Fact]
    public async Task Only_admins_and_hospital_managers_read_the_ops_view()
    {
        foreach (var role in new[] { "Admin", "HospitalManager" })
        {
            var browser = await SignedInAsync(role, Site1);
            await GetOkAsync(browser, "/api/v1/ops/summary");
            await GetOkAsync(browser, "/api/v1/ops/devices");
        }

        foreach (var role in new[] { "DEO", "Nurse", "Doctor" })
        {
            var browser = await SignedInAsync(role, Site1);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Get, "/api/v1/ops/summary", xsrf: false, activity: true)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.SendAsync(HttpMethod.Get, "/api/v1/ops/devices", xsrf: false, activity: true)).StatusCode);
        }

        // A role at one hospital gives nothing in a central session, which reads all of them.
        foreach (var second in new[] { "Admin", "HospitalManager" })
        {
            var both = await env.BothAsync("Coordinator", second);
            Assert.Equal(HttpStatusCode.Forbidden, (await both.SendAsync(HttpMethod.Get, "/api/v1/ops/summary", xsrf: false, activity: true)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await both.SendAsync(HttpMethod.Get, "/api/v1/ops/devices", xsrf: false, activity: true)).StatusCode);
        }

        var coordinator = await CentralAsync("Coordinator", env.Api, env.Clock);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.SendAsync(HttpMethod.Get, "/api/v1/ops/devices", xsrf: false, activity: true)).StatusCode);

        var (display, _) = await env.DeviceBrowserAsync(Site1, "display");
        Assert.Equal(HttpStatusCode.Unauthorized, (await display.SendAsync(HttpMethod.Get, "/api/v1/ops/devices", xsrf: false)).StatusCode);
    }

    [Fact]
    public async Task A_device_reports_its_unsent_commands_and_storage_on_any_call_even_without_a_session()
    {
        var (tablet, tabletId) = await env.DeviceBrowserAsync(Site1, "tablet");
        // No staff signed in: the call is refused, but the device's own report still counts (an idle tablet's sync keeps reporting).
        var refused = await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("3", "90", "0"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        var device = Device(await GetOkAsync(await SignedInAsync("HospitalManager", Site1), "/api/v1/ops/devices"), tabletId)!.Value;
        Assert.Equal(3, device.GetProperty("backlog").GetInt32());
        Assert.Equal(env.Clock.GetUtcNow().AddSeconds(-90), device.GetProperty("oldestUnsentAt").GetDateTimeOffset());
        Assert.False(device.GetProperty("storagePersisted").GetBoolean());
        Assert.Equal("unsent", device.GetProperty("status").GetString());
        Assert.Equal("S01", device.GetProperty("siteCode").GetString());
        Assert.Equal("tablet", device.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_device_that_never_reported_shows_no_backlog_an_unreadable_report_changes_nothing_and_a_huge_one_is_clamped()
    {
        var (tablet, tabletId) = await env.DeviceBrowserAsync(Site1, "tablet");
        var manager = await SignedInAsync("HospitalManager", Site1);

        var silent = Device(await GetOkAsync(manager, "/api/v1/ops/devices"), tabletId)!.Value;
        Assert.Equal(JsonValueKind.Null, silent.GetProperty("backlog").ValueKind);
        Assert.Equal("never_seen", silent.GetProperty("status").GetString());

        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("2", "30"));
        foreach (var junk in new[] { "-1", "lots", "" })
        {
            await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report(junk, "30"));
        }

        Assert.Equal(2, Device(await GetOkAsync(manager, "/api/v1/ops/devices"), tabletId)!.Value.GetProperty("backlog").GetInt32());

        // Fail safe: a number too large to store is clamped, never read as "no report" (which would leave an old 0 standing).
        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("99999999999999999999", "30"));
        Assert.Equal(100_000, Device(await GetOkAsync(manager, "/api/v1/ops/devices"), tabletId)!.Value.GetProperty("backlog").GetInt32());
    }

    [Fact]
    public async Task Ops_lists_and_alerts_only_the_callers_site_and_a_central_admin_sees_every_site()
    {
        var (site1Tablet, site1Id) = await env.DeviceBrowserAsync(Site1, "tablet");
        var (site2Tablet, site2Id) = await env.DeviceBrowserAsync(Site2, "tablet");
        // Oldest unsent 20 minutes old: both alert at once.
        await site1Tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("1", "1200"));
        await site2Tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("1", "1200"));

        var manager2 = await SignedInAsync("HospitalManager", Site2);
        var devices = await GetOkAsync(manager2, "/api/v1/ops/devices");
        Assert.Null(Device(devices, site1Id));
        Assert.NotNull(Device(devices, site2Id));
        Assert.All(devices.EnumerateArray(), d => Assert.Equal("S02", d.GetProperty("siteCode").GetString()));
        var summary = await GetOkAsync(manager2, "/api/v1/ops/summary");
        Assert.Null(Alert(summary, site1Id));
        Assert.NotNull(Alert(summary, site2Id));
        Assert.Equal("site", summary.GetProperty("scope").GetString());
        Assert.Equal(["S02"], summary.GetProperty("requestsBySite").EnumerateArray().Select(r => r.GetProperty("siteCode").GetString()));

        var admin = await CentralAsync("Admin", env.Api, env.Clock);
        var all = await GetOkAsync(admin, "/api/v1/ops/devices");
        Assert.NotNull(Device(all, site1Id));
        Assert.NotNull(Device(all, site2Id));
        var central = await GetOkAsync(admin, "/api/v1/ops/summary");
        Assert.NotNull(Alert(central, site1Id));
        Assert.NotNull(Alert(central, site2Id));
        Assert.Equal("all_sites", central.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task N33_the_alert_fires_when_the_oldest_unsent_command_is_10_minutes_old_and_clears_when_sent()
    {
        var clock = new TestClock { Now = env.Clock.Now };
        await using var api = env.Create(clock: clock);
        var admin = await CentralAsync("Admin", api, clock);
        var (tablet, tabletId) = await env.DeviceBrowserAsync(Site1, "tablet", api);

        // Two triages saved offline 1 minute ago; the tablet then reaches the server once and goes quiet (B6).
        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("2", "60"));
        var start = await GetOkAsync(admin, "/api/v1/ops/summary");
        Assert.Null(Alert(start, tabletId));
        Assert.True(start.GetProperty("oldestUnsyncedSeconds").GetInt32() >= 60);

        clock.Now = clock.Now.AddMinutes(9).AddSeconds(-1);
        Assert.Null(Alert(await GetOkAsync(admin, "/api/v1/ops/summary"), tabletId));
        Assert.Equal("unsent", Device(await GetOkAsync(admin, "/api/v1/ops/devices"), tabletId)!.Value.GetProperty("status").GetString());

        clock.Now = clock.Now.AddSeconds(1);
        var fired = await GetOkAsync(admin, "/api/v1/ops/summary");
        var alert = Alert(fired, tabletId)!.Value;
        Assert.Equal("device_backlog", alert.GetProperty("kind").GetString());
        Assert.Equal(2, alert.GetProperty("backlog").GetInt32());
        Assert.Equal("S01", alert.GetProperty("siteCode").GetString());
        Assert.Equal(600, alert.GetProperty("oldestUnsentSeconds").GetInt32());
        Assert.Equal(540, alert.GetProperty("notSeenSeconds").GetInt32());
        Assert.Equal("alert", Device(await GetOkAsync(admin, "/api/v1/ops/devices"), tabletId)!.Value.GetProperty("status").GetString());

        // Back in range: the sync sends both and reports an empty queue; the alert clears.
        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("0"));
        Assert.Null(Alert(await GetOkAsync(admin, "/api/v1/ops/summary"), tabletId));
        Assert.Equal("ok", Device(await GetOkAsync(admin, "/api/v1/ops/devices"), tabletId)!.Value.GetProperty("status").GetString());
    }

    [Fact]
    public async Task N33_a_backlog_reported_without_its_age_counts_from_the_report_so_it_still_alerts()
    {
        var clock = new TestClock { Now = env.Clock.Now };
        await using var api = env.Create(clock: clock);
        var admin = await CentralAsync("Admin", api, clock);
        var (tablet, tabletId) = await env.DeviceBrowserAsync(Site1, "tablet", api);

        // Fail safe: a missing or unreadable age never hides the backlog; it counts from the first report.
        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("1", "soon"));
        clock.Now = clock.Now.AddMinutes(5);
        // A later report of the same backlog without an age keeps the first time, so the alert is not pushed back.
        await tablet.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, tweak: Report("1"));
        clock.Now = clock.Now.AddMinutes(5);

        Assert.NotNull(Alert(await GetOkAsync(admin, "/api/v1/ops/summary"), tabletId));
    }

    [Fact]
    public async Task The_summary_counts_requests_and_latency_and_reports_errors_and_health()
    {
        var admin = await CentralAsync("Admin", env.Api, env.Clock);
        for (var i = 0; i < 5; i++)
        {
            await admin.SendAsync(HttpMethod.Get, "/api/v1/session", xsrf: false, activity: true);
        }

        var summary = await GetOkAsync(admin, "/api/v1/ops/summary");
        Assert.True(summary.GetProperty("requests15m").GetInt32() >= 5);
        Assert.True(summary.GetProperty("readP95Ms").GetDouble() >= 0);
        Assert.Equal(JsonValueKind.Number, summary.GetProperty("errorRate").ValueKind);
        Assert.Equal(JsonValueKind.Number, summary.GetProperty("signalrConnections").ValueKind);
        Assert.Equal(JsonValueKind.Number, summary.GetProperty("rulesMismatches24h").ValueKind);
        Assert.Equal("ok", summary.GetProperty("health").GetProperty("database").GetString());
        var minutes = summary.GetProperty("minutes").EnumerateArray().ToList();
        Assert.Equal(60, minutes.Count);
        Assert.True(minutes[^1].GetProperty("requests").GetInt32() >= 5);
        Assert.Contains(summary.GetProperty("requestsBySite").EnumerateArray(), s => s.GetProperty("siteCode").GetString() == "S01");
    }
}
