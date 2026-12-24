using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>The demo role switcher exists only with DEMO_MODE (ADR 0009), and the rate limits of N41 / S21.</summary>
public sealed class DemoSwitcherTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    [Fact]
    public async Task By_default_no_demo_route_is_mapped_and_the_session_is_not_a_demo()
    {
        using var client = env.Api.CreateClient();
        var routes = env.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").ToList();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);

        var response = await browser.PostAsync("/api/v1/demo/session", new { role = "Nurse" });

        Assert.DoesNotContain(routes, route => route.Contains("demo", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void No_shipped_configuration_turns_demo_mode_on()
    {
        var files = new[] { "src/TriageHub.Api" }.SelectMany(dir => Directory.GetFiles(Repository.Path(dir), "appsettings*.json"))
            .Concat(Directory.GetFiles(Repository.Root, "compose*.y*ml"))
            .Concat(Directory.EnumerateFiles(Repository.Path("deploy"), "*", SearchOption.AllDirectories))
            .ToList();
        var on = new Regex(@"(Demo__Mode|DEMO_MODE)\s*[:=]\s*[""']?true|""Demo""\s*:\s*\{[^}]*""Mode""\s*:\s*true", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, file => on.IsMatch(File.ReadAllText(file)));
    }

    [Fact]
    public async Task With_demo_mode_a_role_switcher_signs_in_without_a_password()
    {
        await using var api = env.Create(new Dictionary<string, string> { ["Demo:Mode"] = "true" });
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);

        var switched = await browser.PostAsync("/api/v1/demo/session", new { role = "Doctor" });

        Assert.Equal(HttpStatusCode.Created, switched.StatusCode);
        var session = (await Browser.JsonAsync(await browser.GetAsync("/api/v1/session")));
        Assert.Equal("Doctor", session.GetProperty("roles")[0].GetString());
        Assert.True(session.GetProperty("demo").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.PostAsync("/api/v1/demo/session", new { role = "Wizard" })).StatusCode);
    }

    [Fact]
    public async Task The_real_sign_in_reports_no_demo()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1);
        await browser.SignInAsync("s01.nurse");

        Assert.False((await Browser.JsonAsync(await browser.GetAsync("/api/v1/session"))).GetProperty("demo").GetBoolean());
    }
}

public sealed class RateLimitTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly Dictionary<string, string> Small = new()
    {
        ["RateLimits:IpPerMinute"] = "3",
        ["RateLimits:WritesPerMinute"] = "3",
        ["RateLimits:ReadsPerMinute"] = "5",
    };

    private ApiFactory Limited(TestClock clock, Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>(Small);
        foreach (var (name, value) in extra ?? [])
        {
            settings[name] = value;
        }

        return env.Create(settings, clock);
    }

    [Fact]
    public async Task Sign_in_resume_and_enrolment_share_ten_attempts_a_minute_per_ip_by_default()
    {
        var clock = new TestClock();
        await using var api = env.Create(clock: clock, defaultLimits: true);
        var browser = env.NewBrowser(api);

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            codes.Add((await browser.SignInAsync("nobody.here")).StatusCode);
        }

        Assert.Equal(10, codes.Count(c => c == HttpStatusCode.Unauthorized));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
    }

    [Fact]
    public async Task The_ip_limit_covers_resume_and_enrolment_and_resets_each_minute()
    {
        var clock = new TestClock();
        await using var api = Limited(clock);
        var browser = env.NewBrowser(api);

        for (var i = 0; i < 3; i++)
        {
            await browser.SignInAsync("nobody.here");
        }

        var resume = await browser.PostAsync("/api/v1/session/resume", new { staffId = Guid.NewGuid(), pin = "1234" });
        var enrol = await browser.PostAsync("/api/v1/devices/enrol", new { code = "0000000000" });
        Assert.Equal(HttpStatusCode.TooManyRequests, resume.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, enrol.StatusCode);
        Assert.True(resume.Headers.RetryAfter is not null);

        clock.Now = clock.GetUtcNow().AddMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.SignInAsync("nobody.here")).StatusCode);
    }

    [Fact]
    public async Task A_spoofed_forwarded_for_header_does_not_change_the_ip_partition()
    {
        var clock = new TestClock();
        await using var api = Limited(clock);
        var browser = env.NewBrowser(api);

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            var n = i;
            codes.Add((await browser.SendAsync(HttpMethod.Post, "/api/v1/session", new { userName = "x", password = "y", pin = "1234" },
                tweak: r => r.Headers.Add("X-Forwarded-For", $"203.0.113.{n + 1}"))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
    }

    [Fact]
    public async Task After_sign_in_writes_and_reads_are_limited_per_device()
    {
        var clock = new TestClock();
        await using var api = Limited(clock, new() { ["RateLimits:IpPerMinute"] = "1000" });
        var (a, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);
        var (b, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);
        await a.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", SessionEnvironment.Site1)));
        await b.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", SessionEnvironment.Site1)));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await a.PostAsync("/api/v1/session/lock")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.PostAsync("/api/v1/session/lock")).StatusCode);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/api/v1/session")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.GetAsync("/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await b.PostAsync("/api/v1/session/lock")).StatusCode);
    }

    [Fact]
    public async Task A_patient_search_counts_as_a_read_so_it_never_uses_up_the_registrations()
    {
        var clock = new TestClock();
        await using var api = Limited(clock, new() { ["RateLimits:IpPerMinute"] = "1000" });
        var (desk, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk", api);
        await desk.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("DEO", SessionEnvironment.Site1)));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await desk.PostAsync("/api/v1/patients/search", new { q = "Synthetic" })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await desk.PostAsync("/api/v1/patients/search", new { q = "Synthetic" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await desk.PostAsync("/api/v1/session/lock")).StatusCode);
    }

    [Fact]
    public async Task One_staff_member_is_limited_across_devices()
    {
        var clock = new TestClock();
        await using var api = Limited(clock, new() { ["RateLimits:IpPerMinute"] = "1000" });
        var staff = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var (a, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);
        var (b, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, api: api);
        await a.SignInAsync(SessionEnvironment.UserName(staff));
        await b.SignInAsync(SessionEnvironment.UserName(staff));

        await a.PostAsync("/api/v1/session/lock");
        await a.PostAsync("/api/v1/session/lock");
        await b.PostAsync("/api/v1/session/lock");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await b.PostAsync("/api/v1/session/lock")).StatusCode);
    }
}
