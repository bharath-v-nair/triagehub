using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The local stack's test logins and dev enrolment (deploy/db/seed/dev-logins.sql, README "Sign in on the local stack"):
/// the documented values work through the real sign-in, and the enrolment route exists only in Development with the switch on.
/// Each test makes its own database, so a code one test redeems is never another's.
/// </summary>
public sealed class DevSignInTests(PostgresFixture postgres)
{
    private const string Password = "dev-only-pass";
    private const string DevPin = "4821";
    private const string TotpSecret = "DEVONLYTOTPKEY23";
    private static readonly Dictionary<string, string> On = new() { ["Dev:Enrolment"] = "true", ["RateLimits:IpPerMinute"] = "100000" };

    private async Task<(TestDatabase Database, TestClock Clock)> DevDatabaseAsync()
    {
        var database = await postgres.CreateDatabaseAsync("devsignin", migrateAndSeed: true);
        await LoadDevLoginsAsync(database);
        return (database, new TestClock());
    }

    private static async Task LoadDevLoginsAsync(TestDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.System);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(Repository.Path("deploy", "db", "seed", "dev-logins.sql"), TestContext.Current.CancellationToken), connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static ApiFactory Api(TestDatabase database, TestClock clock, Dictionary<string, string> settings) => new(database.App, database.System, clock, settings);

    private static Browser NewBrowser(ApiFactory api, TestClock clock) =>
        new(api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }), clock);

    [Fact]
    public async Task A_seeded_code_enrols_the_browser_and_the_documented_logins_sign_in()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var laptop = NewBrowser(api, clock);

        var enrolled = await laptop.GetAsync("/api/v1/dev/enrol?code=dev-laptop-1");

        Assert.Equal(HttpStatusCode.Redirect, enrolled.StatusCode);
        Assert.Equal("/", enrolled.Headers.Location?.OriginalString);
        var cookie = laptop.RawSetCookies[Browser.DeviceCookie].ToLowerInvariant();
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Equal(HttpStatusCode.Created, (await laptop.SignInAsync("s01.nurse", password: Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await laptop.SignInAsync("s01.doctor", password: Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.SignInAsync("s01.nurse", password: "wrong-pass")).StatusCode);

        var admin = NewBrowser(api, clock);
        await admin.GetAsync("/api/v1/dev/enrol?code=dev-laptop-2");
        var signIn = await admin.PostAsync("/api/v1/session", new
        {
            userName = "central.admin",
            password = Password,
            totp = SessionEnvironment.TotpAt(clock.GetUtcNow(), TotpSecret),
        });
        Assert.Equal(HttpStatusCode.Created, signIn.StatusCode);
    }

    [Fact]
    public async Task A_code_works_once_and_an_unknown_code_enrols_nothing()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);

        var first = await NewBrowser(api, clock).GetAsync("/api/v1/dev/enrol?code=dev-phone-1");
        var phone = NewBrowser(api, clock);
        var again = await phone.GetAsync("/api/v1/dev/enrol?code=dev-phone-1");
        var unknown = await phone.GetAsync("/api/v1/dev/enrol?code=dev-phone-99");
        var none = await phone.GetAsync("/api/v1/dev/enrol");

        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Null(phone.Cookie(Browser.DeviceCookie));
    }

    [Fact]
    public async Task Loading_the_logins_again_on_the_next_start_keeps_used_codes_used()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        await NewBrowser(api, clock).GetAsync("/api/v1/dev/enrol?code=dev-laptop-1");

        await LoadDevLoginsAsync(database);

        Assert.Equal(6L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.device_enrolment where id::text like '01930000-0004-%'"));
        Assert.Equal(HttpStatusCode.BadRequest, (await NewBrowser(api, clock).GetAsync("/api/v1/dev/enrol?code=dev-laptop-1")).StatusCode);
        var laptop = NewBrowser(api, clock);
        Assert.Equal(HttpStatusCode.Redirect, (await laptop.GetAsync("/api/v1/dev/enrol?code=dev-laptop-2")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await laptop.SignInAsync("s01.nurse", password: Password)).StatusCode);
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task A_link_from_another_site_cannot_redeem_a_code(string fetchSite)
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var browser = NewBrowser(api, clock);

        var response = await browser.SendAsync(HttpMethod.Get, "/api/v1/dev/enrol?code=dev-laptop-1", xsrf: false, tweak: r => r.Headers.Add("Sec-Fetch-Site", fetchSite));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(browser.Cookie(Browser.DeviceCookie));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.device_enrolment where used_at is not null"));
    }

    [Fact]
    public async Task A_typed_address_the_service_worker_refetches_still_redeems_a_code()
    {
        // Once the app's service worker is installed it re-fetches typed navigations itself, so they arrive as same-origin.
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var browser = NewBrowser(api, clock);

        var response = await browser.SendAsync(HttpMethod.Get, "/api/v1/dev/enrol?code=dev-laptop-1", xsrf: false, tweak: r => r.Headers.Add("Sec-Fetch-Site", "same-origin"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.NotNull(browser.Cookie(Browser.DeviceCookie));
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync("s01.nurse", password: Password)).StatusCode);
    }

    [Fact]
    public async Task The_quick_sign_in_page_shows_the_buttons_and_the_dev_pin()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);

        var page = await NewBrowser(api, clock).GetAsync("/api/v1/dev");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains(DevPin, html);
        foreach (var kind in new[] { "desk", "tablet", "laptop", "wall_board" })
        {
            Assert.Contains($"data-kind=\"{kind}\"", html);
        }

        foreach (var role in new[] { "DEO", "Nurse", "Doctor", "HospitalManager", "Admin", "Coordinator", "Analyst", "Biostatistician" })
        {
            Assert.Contains($"data-role=\"{role}\"", html);
        }
    }

    [Theory]
    [InlineData("desk", "DEO")]
    [InlineData("tablet", "Nurse")]
    [InlineData("laptop", "Doctor")]
    [InlineData("laptop", "HospitalManager")]
    public async Task One_click_enrols_the_browser_and_signs_in_a_role_with_the_dev_pin(string kind, string role)
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var browser = NewBrowser(api, clock);

        var enrolled = await browser.PostAsync("/api/v1/dev/device", new { kind });
        var signedIn = await browser.PostAsync("/api/v1/dev/session", new { role });

        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        Assert.Equal(kind, (await Browser.JsonAsync(enrolled)).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.Created, signedIn.StatusCode);
        var session = await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"));
        Assert.Equal(role, session.GetProperty("roles")[0].GetString());
        Assert.Equal(kind, session.GetProperty("deviceKind").GetString());
        var staffId = session.GetProperty("staffId").GetGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/session/resume", new { staffId, pin = "0001" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/session/resume", new { staffId, pin = DevPin })).StatusCode);
    }

    [Fact]
    public async Task One_click_pairs_the_browser_as_a_wall_board_that_reads_its_board_and_never_signs_in()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var tv = NewBrowser(api, clock);

        var enrolled = await tv.PostAsync("/api/v1/dev/device", new { kind = "wall_board" });

        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        Assert.Equal("wall_board", (await Browser.JsonAsync(enrolled)).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await tv.PostAsync("/api/v1/dev/session", new { role = "Nurse" })).StatusCode);
    }

    [Fact]
    public async Task One_click_signs_in_the_central_admin_who_sees_every_site_and_resumes_with_the_password()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var browser = NewBrowser(api, clock);
        await browser.PostAsync("/api/v1/dev/device", new { kind = "laptop" });

        Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/dev/session", new { role = "Admin" })).StatusCode);
        var session = await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"));
        Assert.Equal("Admin", session.GetProperty("roles")[0].GetString());
        var sites = (await Browser.JsonAsync(await browser.GetAsync("/api/v1/ops/devices"))).EnumerateArray().Select(d => d.GetProperty("siteCode").GetString()).Distinct().Count();
        Assert.Equal(7, sites);
        var staffId = session.GetProperty("staffId").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/v1/session/resume", new { staffId, pin = DevPin })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/session/resume", new { staffId, password = "dev-only-pass" })).StatusCode);
    }

    [Fact]
    public async Task One_click_signs_in_the_central_coordinator_who_lands_on_the_seven_site_overview()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var browser = NewBrowser(api, clock);
        await browser.PostAsync("/api/v1/dev/device", new { kind = "laptop" });

        Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/dev/session", new { role = "Coordinator" })).StatusCode);
        var session = await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"));
        Assert.Equal("Coordinator", session.GetProperty("roles")[0].GetString());
        var overview = await Browser.JsonAsync(await browser.GetAsync("/api/v1/overview/sites"));
        Assert.Equal(7, overview.GetProperty("sites").GetArrayLength());
    }

    [Fact]
    public async Task Quick_sign_in_refuses_an_unknown_kind_or_role_and_needs_an_enrolled_browser()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var stranger = NewBrowser(api, clock);
        var browser = NewBrowser(api, clock);
        await browser.PostAsync("/api/v1/dev/device", new { kind = "tablet" });

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/v1/dev/device", new { kind = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/v1/dev/session", new { role = "FieldCoordinator" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync("/api/v1/dev/session", new { role = "Nurse" })).StatusCode);
    }

    [Fact]
    public async Task The_start_page_has_one_button_per_screen_says_one_window_is_one_device_and_names_the_command_that_opens_them_all()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);

        var html = await (await NewBrowser(api, clock).GetAsync("/api/v1/dev")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        foreach (var (screen, device, role) in new[]
        {
            ("desk", "desk", "DEO"), ("nurse", "tablet", "Nurse"), ("doctor", "laptop", "Doctor"),
            ("wall", "wall_board", ""), ("waiting-room", "display", ""), ("overview", "laptop", "Coordinator"), ("study-data", "laptop", "Analyst"),
        })
        {
            Assert.Matches($"data-screen=\"{screen}\"[^>]*data-device=\"{device}\"[^>]*data-role=\"{role}\"", html);
        }

        Assert.Contains("One browser window is one device", html);
        Assert.Contains("deploy/demo/open-ed.sh --all", html);
        Assert.Contains("/signin?manual=1", html);
    }

    [Fact]
    public async Task The_demo_info_names_the_start_page_and_the_pin_for_any_browser()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);

        var response = await NewBrowser(api, clock).GetAsync("/api/v1/dev/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var info = await Browser.JsonAsync(response);
        Assert.Equal(DevPin, info.GetProperty("pin").GetString());
        Assert.Equal("/api/v1/dev", info.GetProperty("startPage").GetString());
    }

    [Fact]
    public async Task One_click_pairs_the_browser_as_the_waiting_room_display_never_as_the_wall_board()
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var tv = NewBrowser(api, clock);

        var enrolled = await tv.PostAsync("/api/v1/dev/device", new { kind = "display" });

        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        Assert.Equal("display", (await Browser.JsonAsync(enrolled)).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync("/api/v1/display")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await tv.GetAsync("/api/v1/wall-board")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await tv.PostAsync("/api/v1/dev/session", new { role = "Nurse" })).StatusCode);
    }

    [Theory]
    [InlineData("display")]
    [InlineData("wall_board")]
    public async Task A_paired_screen_learns_its_own_kind_from_the_session_call_with_no_staff_member(string kind)
    {
        // The app routes a TV by the session call (S6 opens /display only for a display): a screen has no staff session, so
        // the call answers with the device alone; a staff device with no session is still refused.
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, On);
        var tv = NewBrowser(api, clock);
        await tv.PostAsync("/api/v1/dev/device", new { kind });
        var tablet = NewBrowser(api, clock);
        await tablet.PostAsync("/api/v1/dev/device", new { kind = "tablet" });

        var response = await tv.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await Browser.JsonAsync(response);
        Assert.Equal(kind, session.GetProperty("deviceKind").GetString());
        Assert.False(session.TryGetProperty("staffId", out _));
        Assert.Equal(0, session.GetProperty("roles").GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await tablet.GetAsync("/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser(api, clock).GetAsync("/api/v1/session")).StatusCode);
    }

    [Theory]
    [InlineData("Production", "true")]
    [InlineData("Staging", "true")]
    [InlineData("Development", "false")]
    public async Task Outside_Development_or_without_the_switch_the_routes_do_not_exist(string environment, string enrolment)
    {
        var (database, clock) = await DevDatabaseAsync();
        await using var api = Api(database, clock, new() { ["environment"] = environment, ["Dev:Enrolment"] = enrolment });
        var browser = NewBrowser(api, clock);
        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();

        var response = await browser.GetAsync("/api/v1/dev/enrol?code=dev-laptop-1");

        Assert.DoesNotContain(routes, route => Regex.IsMatch(route, "/dev(/|$)", RegexOptions.IgnoreCase));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/dev")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/dev/info")).StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/dev/device", new { kind = "laptop" })).StatusCode);
        Assert.Null(browser.Cookie(Browser.DeviceCookie));
        Assert.Null(browser.Cookie(Browser.DeviceCookie));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.device_enrolment where used_at is not null"));
    }

    [Fact]
    public void The_api_image_and_its_settings_leave_the_demo_switch_off()
    {
        // The API image runs as Production unless a demo stack says otherwise (compose.yaml, deploy/hosted/start.sh), so the
        // start page, /dev/info and the PIN they carry are never mapped in a deployment that sets nothing.
        var dockerfile = File.ReadAllText(Repository.Path("deploy", "api", "Dockerfile"));
        Assert.DoesNotContain("ASPNETCORE_ENVIRONMENT", dockerfile);
        Assert.DoesNotContain("Dev__Enrolment", dockerfile);
        var built = new[] { $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}" };
        foreach (var settings in Directory.EnumerateFiles(Repository.Path("src"), "appsettings*.json", SearchOption.AllDirectories).Where(f => !built.Any(f.Contains)))
        {
            Assert.DoesNotMatch("\"Enrolment\"\\s*:\\s*true", File.ReadAllText(settings));
        }
    }
}
