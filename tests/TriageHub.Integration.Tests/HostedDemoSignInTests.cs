using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The hosted demo's one-tap sign-in (<c>Demo:Enabled</c>, step P4a piece 1). It runs in any environment, including Production,
/// but only when the switch is on; the dev routes stay off there. Staff are the seeded synthetic ones, with no test logins loaded
/// (the hosted image does not run dev-logins.sql), so the only way in is the page's own routes.
/// </summary>
public sealed class HostedDemoSignInTests(PostgresFixture postgres)
{
    private const string Pin = "4821";
    private static readonly Dictionary<string, string> On = new() { ["environment"] = "Production", ["Demo:Enabled"] = "true", ["RateLimits:IpPerMinute"] = "100000" };

    private async Task<(ApiFactory Api, TestClock Clock, TestDatabase Database)> StartAsync(Dictionary<string, string> settings)
    {
        var database = await postgres.CreateDatabaseAsync("hosteddemo", migrateAndSeed: true);
        var clock = new TestClock();
        return (new ApiFactory(database.App, database.System, clock, settings), clock, database);
    }

    private static Browser NewBrowser(ApiFactory api, TestClock clock) =>
        new(api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }), clock);

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    public async Task With_the_switch_off_the_demo_routes_do_not_exist_and_nobody_is_signed_in(string? enabled)
    {
        var settings = new Dictionary<string, string> { ["environment"] = "Production" };
        if (enabled is not null)
        {
            settings["Demo:Enabled"] = enabled;
        }

        var (api, clock, database) = await StartAsync(settings);
        await using var _ = api;
        var browser = NewBrowser(api, clock);
        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();

        Assert.DoesNotContain(routes, route => Regex.IsMatch(route, "/try(/|$)", RegexOptions.IgnoreCase));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/try")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/try/info")).StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/try/device", new { kind = "laptop" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/try/session", new { role = "Doctor" })).StatusCode);
        Assert.Null(browser.Cookie(Browser.DeviceCookie));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.device_enrolment where used_at is not null"));
    }

    [Fact]
    public async Task With_the_switch_on_in_Production_the_dev_routes_are_still_absent()
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;
        var browser = NewBrowser(api, clock);

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/dev")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/dev/enrol?code=dev-laptop-1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/v1/dev/info")).StatusCode);
    }

    [Fact]
    public async Task The_old_start_address_opens_the_start_screen_and_clears_what_an_older_visit_left()
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;

        var answer = await NewBrowser(api, clock).GetAsync("/api/v1/try");

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal("/start", answer.Headers.Location?.ToString());
        Assert.Equal("\"storage\"", Assert.Single(answer.Headers.GetValues("Clear-Site-Data")));
    }

    /// <summary>
    /// Why the old demo said "no open shift" to the right PIN: a tap on another role makes the browser a new device, and a shift
    /// belongs to the device it began on. So the names of the last role are of no use after a tap, and the app drops them.
    /// </summary>
    [Fact]
    public async Task A_tap_on_the_doctor_makes_a_new_device_where_the_nurse_has_no_shift_and_a_tap_on_the_nurse_works_again()
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;
        var browser = NewBrowser(api, clock);
        async Task<Guid> TapAsync(string kind, string role)
        {
            Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/try/device", new { kind })).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync("/api/v1/try/session", new { role })).StatusCode);
            return (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("staffId").GetGuid();
        }

        var nurse = await TapAsync("tablet", "Nurse");
        var doctor = await TapAsync("laptop", "Doctor");
        var refused = await browser.PostAsync("/api/v1/session/resume", new { staffId = nurse, pin = Pin });

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("no_shift", (await Browser.JsonAsync(refused)).GetProperty("code").GetString());
        Assert.NotEqual(nurse, doctor);
        Assert.Equal(nurse, await TapAsync("tablet", "Nurse"));
    }

    [Fact]
    public async Task The_info_names_the_page_and_the_pin()
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;

        var response = await NewBrowser(api, clock).GetAsync("/api/v1/try/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var info = await Browser.JsonAsync(response);
        Assert.Equal(Pin, info.GetProperty("pin").GetString());
        Assert.Equal("/api/v1/try", info.GetProperty("startPage").GetString());
    }

    [Theory]
    [InlineData("desk", "DEO")]
    [InlineData("tablet", "Nurse")]
    [InlineData("laptop", "Doctor")]
    [InlineData("laptop", "Coordinator")]
    [InlineData("laptop", "Analyst")]
    public async Task One_tap_enrols_the_browser_and_signs_in_each_staff_role_and_the_pin_unlocks_it(string kind, string role)
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;
        var browser = NewBrowser(api, clock);

        var enrolled = await browser.PostAsync("/api/v1/try/device", new { kind });
        var signedIn = await browser.PostAsync("/api/v1/try/session", new { role });

        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        Assert.Equal(HttpStatusCode.Created, signedIn.StatusCode);
        var session = await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"));
        Assert.Equal(role, session.GetProperty("roles")[0].GetString());
        Assert.Equal(kind, session.GetProperty("deviceKind").GetString());
        if (role is not ("Coordinator" or "Analyst"))
        {
            var staffId = session.GetProperty("staffId").GetGuid();
            Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/session/resume", new { staffId, pin = "0001" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/session/resume", new { staffId, pin = Pin })).StatusCode);
        }
    }

    [Theory]
    [InlineData("wall_board", "/api/v1/wall-board")]
    [InlineData("display", "/api/v1/display")]
    public async Task One_tap_pairs_a_tv_that_reads_its_screen_and_never_signs_in(string kind, string path)
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;
        var tv = NewBrowser(api, clock);

        Assert.Equal(HttpStatusCode.Created, (await tv.PostAsync("/api/v1/try/device", new { kind })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await tv.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await tv.PostAsync("/api/v1/try/session", new { role = "Nurse" })).StatusCode);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("HospitalManager")]
    [InlineData("Biostatistician")]
    public async Task A_role_the_page_does_not_offer_is_refused(string role)
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;
        var browser = NewBrowser(api, clock);
        await browser.PostAsync("/api/v1/try/device", new { kind = "laptop" });

        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/v1/try/session", new { role })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_device_kind_and_a_browser_with_no_device_get_nothing()
    {
        var (api, clock, _) = await StartAsync(On);
        await using var _ = api;

        Assert.Equal(HttpStatusCode.BadRequest, (await NewBrowser(api, clock).PostAsync("/api/v1/try/device", new { kind = "workstation" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser(api, clock).PostAsync("/api/v1/try/session", new { role = "Nurse" })).StatusCode);
    }

    /// <summary>The start screen and the demo bar follow a mark in index.html: only the hosted demo's Dockerfile writes it.</summary>
    [Fact]
    public void Only_the_hosted_demo_image_has_the_demo_mark()
    {
        Assert.Contains("triagehub-demo", File.ReadAllText(Repository.Path("deploy", "hosted", "Dockerfile")));
        Assert.DoesNotContain("triagehub-demo", File.ReadAllText(Repository.Path("web", "src", "index.html")));
        Assert.DoesNotContain("triagehub-demo", File.ReadAllText(Repository.Path("deploy", "web", "Dockerfile")));
        Assert.DoesNotContain("triagehub-demo", File.ReadAllText(Repository.Path("compose.yaml")));
    }

    [Fact]
    public void The_hosted_image_runs_as_Production_with_the_demo_switch_and_loads_no_test_logins()
    {
        var start = File.ReadAllText(Repository.Path("deploy", "hosted", "start.sh"));
        Assert.Contains("Demo__Enabled=true", start);
        foreach (var kind in new[] { "tablet", "desk", "laptop" })
        {
            Assert.Contains($"Auth__IdleHideSeconds__{kind}=0", start);
        }

        Assert.Matches("HOSTED_ENVIRONMENT:-Production", start);
        Assert.DoesNotContain("dev-logins.sql", string.Join('\n', start.Split('\n').Where(l => !l.TrimStart().StartsWith('#'))));
        Assert.DoesNotContain("dev-logins.sql", File.ReadAllText(Repository.Path("deploy", "hosted", "Dockerfile")));
        var render = File.ReadAllText(Repository.Path("render.yaml"));
        Assert.DoesNotContain("DEMO_GATE_PASSWORD", string.Join('\n', render.Split('\n').Where(l => !l.TrimStart().StartsWith('#'))));
    }
}

/// <summary>
/// An open demo lets anyone type into fields that show on public boards, so with <c>Demo:Enabled</c> a written request may carry
/// only short plain text. Off, nothing changes.
/// </summary>
public sealed class DemoInputGuardTests(PostgresFixture postgres)
{
    private static readonly Dictionary<string, string> On = new() { ["environment"] = "Production", ["Demo:Enabled"] = "true", ["RateLimits:IpPerMinute"] = "100000" };

    private async Task<(ApiFactory Api, Browser Browser)> StartAsync(Dictionary<string, string> settings)
    {
        var database = await postgres.CreateDatabaseAsync("demoguard", migrateAndSeed: true);
        var clock = new TestClock();
        var api = new ApiFactory(database.App, database.System, clock, settings);
        return (api, new Browser(api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }), clock));
    }

    [Theory]
    [InlineData("<b>hello</b>")]
    [InlineData("x<script>alert(1)</script>")]
    [InlineData("line\u0007bell")]
    public async Task Markup_and_control_characters_in_a_written_field_are_refused(string text)
    {
        var (api, browser) = await StartAsync(On);
        await using var _ = api;

        var response = await browser.PostAsync("/api/v1/try/session", new { role = text });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_long_text_even_deep_in_the_body_is_refused_and_a_short_one_passes_through()
    {
        var (api, browser) = await StartAsync(On);
        await using var _ = api;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await browser.PostAsync("/api/v1/try/session", new { items = new[] { new { note = new string('a', 121) } } })).StatusCode);
        Assert.NotEqual(HttpStatusCode.UnprocessableEntity, (await browser.PostAsync("/api/v1/try/session", new { role = new string('a', 120) })).StatusCode);
        Assert.NotEqual(HttpStatusCode.UnprocessableEntity, (await browser.PostAsync("/api/v1/try/device", new { kind = "laptop" })).StatusCode);
    }

    [Fact]
    public async Task A_huge_body_is_refused_before_it_is_read_in_full()
    {
        var (api, browser) = await StartAsync(On);
        await using var _ = api;

        var response = await browser.PostAsync("/api/v1/try/session", new { role = "Nurse", filler = Enumerable.Repeat("ab", 20_000).ToArray() });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task The_photo_of_a_paper_form_passes_and_its_own_endpoint_judges_it()
    {
        var (api, browser) = await StartAsync(On);
        await using var _ = api;

        // Nobody is signed in: the answer comes from behind the guard, which would say 413 or 422.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/api/v1/paper/photo/read", new { photo = new byte[180_000] })).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await browser.PostAsync("/api/v1/paper/forms", new { photo = new byte[180_000] })).StatusCode);
    }

    [Fact]
    public async Task With_the_switch_off_the_same_request_is_not_judged_by_the_guard()
    {
        var (api, browser) = await StartAsync(new Dictionary<string, string> { ["environment"] = "Production" });
        await using var _ = api;

        var response = await browser.PostAsync("/api/v1/try/session", new { role = "<b>hello</b>" });

        Assert.NotEqual(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }
}

/// <summary>An older hosted image loaded the test logins; the scrub removes them (deploy/hosted/scrub.sql).</summary>
public sealed class HostedScrubTests(PostgresFixture postgres)
{
    [Fact]
    public async Task The_scrub_removes_the_test_passwords_totp_secrets_and_device_codes()
    {
        var database = await postgres.CreateDatabaseAsync("hostedscrub", migrateAndSeed: true);
        foreach (var file in new[] { "dev-logins.sql", Path.Combine("..", "..", "hosted", "scrub.sql") })
        {
            await using var connection = new Npgsql.NpgsqlConnection(database.System);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new Npgsql.NpgsqlCommand(await File.ReadAllTextAsync(Repository.Path("deploy", "db", "seed", file), TestContext.Current.CancellationToken), connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            if (file == "dev-logins.sql")
            {
                Assert.True(await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.staff where password_hash is not null") > 0);
            }
        }

        Assert.Equal(0L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.staff where password_hash is not null or totp_secret is not null"));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(database.Superuser, "select count(*) from identity.device_enrolment where id::text like '01930000-0004-%'"));
    }
}
