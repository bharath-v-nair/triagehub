using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The public page's figures (ADR 0050): no sign-in, so the figures themselves must be safe. The daily totals are written by
/// hand here; Monday 7 Dec 2026 is the first day of the newest week that may be shown on 21 Dec.
/// </summary>
public sealed class PublicFiguresTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Url = "/api/v1/public/figures";
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 3, 30, 0, TimeSpan.Zero);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private TestDatabase _database = null!;
    private TestClock _clock = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await postgres.CreateDatabaseAsync("publicfigures", migrateAndSeed: true);
        await Sql.ExecuteAsync(_database.Superuser, "delete from trial.site_day_summary");
        _clock = new TestClock();
        _clock.Now = Now;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private ApiFactory Api(params (string, string)[] settings) => new(_database.App, _database.System, _clock,
        settings.Append(("PublicFigures:Enabled", "true")).DistinctBy(s => s.Item1).ToDictionary(s => s.Item1, s => s.Item2));

    private static HttpClient Anyone(ApiFactory api) => api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    /// <summary>One day of one hospital.</summary>
    private Task DayAsync(string site, string day, int arrivals, bool synthetic = true) => Sql.ExecuteAsync(_database.Superuser, $"""
        insert into trial.site_day_summary (site_id, day, site_mode, arrivals, triaged, complete, retriage_due, retriage_on_time, door_to_triage_minutes, is_synthetic, is_counted, created_at)
        select id, '{day}', 'control', {arrivals}, {arrivals}, 0, 0, 0, (select array_agg(case when g = 5 then {arrivals} else 0 end order by g) from generate_series(0, 240) g), {synthetic}, false, now()
          from trial.site where code = '{site}'
        """);

    private static async Task<JsonElement> ReadAsync(HttpClient client) =>
        JsonDocument.Parse(await (await client.GetAsync(Url, Cancel)).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Cancel)).RootElement;

    private static JsonElement Site(JsonElement body, string code) => body.GetProperty("sites").EnumerateArray().Single(s => s.GetProperty("code").GetString() == code);

    private static int?[] Weeks(JsonElement owner) => [.. owner.GetProperty("weeks").EnumerateArray().Select(w => w.ValueKind == JsonValueKind.Object ? w.GetProperty("arrivals") : w)
        .Select(v => v.ValueKind == JsonValueKind.Null ? (int?)null : v.GetInt32())];

    [Fact]
    public async Task Off_by_default_the_address_does_not_exist()
    {
        await using var api = new ApiFactory(_database.App, _database.System, _clock);
        Assert.Equal(HttpStatusCode.NotFound, (await Anyone(api).GetAsync(Url, Cancel)).StatusCode);
    }

    [Fact]
    public async Task Anyone_reads_rounded_weeks_and_the_totals_are_sums_of_what_is_shown()
    {
        await DayAsync("S01", "2026-12-07", 60);
        await DayAsync("S01", "2026-12-13", 54); // 114 in the week: 110
        await DayAsync("S02", "2026-12-08", 95); // 100
        await DayAsync("S03", "2026-12-08", 9);  // hidden
        await DayAsync("S01", "2026-11-30", 26); // 30, the week before
        await using var api = Api();
        var body = await ReadAsync(Anyone(api));

        Assert.True(body.GetProperty("isDemo").GetBoolean());
        Assert.Equal(("2026-09-21", "2026-12-13"), (body.GetProperty("from").GetString(), body.GetProperty("to").GetString()));
        Assert.Equal((12, 30, 210), (Weeks(body).Length, Weeks(body)[^2], Weeks(body)[^1]));
        Assert.Equal(240, body.GetProperty("arrivals").GetInt32());
        Assert.Equal((30, 110, 140), (Weeks(Site(body, "S01"))[^2], Weeks(Site(body, "S01"))[^1], Site(body, "S01").GetProperty("arrivals").GetInt32()));
        Assert.All(Weeks(Site(body, "S03")), Assert.Null);
        Assert.Equal(JsonValueKind.Null, Site(body, "S03").GetProperty("arrivals").ValueKind);
        // A hidden small count and no data at all read the same.
        Assert.Equal(Site(body, "S04").GetProperty("weeks").GetRawText(), Site(body, "S03").GetProperty("weeks").GetRawText());
        Assert.Equal(7, body.GetProperty("sites").GetArrayLength());
    }

    [Fact]
    public async Task A_week_appears_only_when_it_ended_seven_days_ago()
    {
        await DayAsync("S01", "2026-12-14", 500);
        await DayAsync("S01", "2026-12-20", 500);
        await DayAsync("S01", "2026-12-13", 40);
        await using (var api = Api())
        {
            Assert.Equal(40, (await ReadAsync(Anyone(api))).GetProperty("arrivals").GetInt32());
        }

        _clock.Now = Now.AddDays(6); // Sunday 27 Dec: the week to 20 Dec ended 7 days ago only on Monday.
        await using (var sunday = Api())
        {
            Assert.Equal("2026-12-13", (await ReadAsync(Anyone(sunday))).GetProperty("to").GetString());
        }

        _clock.Now = Now.AddDays(7);
        await using var monday = Api();
        Assert.Equal(1040, (await ReadAsync(Anyone(monday))).GetProperty("arrivals").GetInt32());
    }

    [Fact]
    public async Task No_waiting_time_and_no_study_phase_is_in_the_answer()
    {
        // Even one waiting time for all hospitals, saved before and after the start dates, is the result of the trial.
        await DayAsync("S01", "2026-12-07", 990);
        await using var api = Api();
        var body = await ReadAsync(Anyone(api));
        Assert.Equal(["arrivals", "computedAt", "from", "hiddenBelow", "isDemo", "roundedTo", "sites", "to", "weeks"], body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["arrivals", "hospitals", "startsOn"], body.GetProperty("weeks")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["arrivals", "code", "name", "weeks"], Site(body, "S01").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task It_takes_no_connection_from_the_pool_of_the_staff()
    {
        await DayAsync("S01", "2026-12-07", 50);
        await using var api = new ApiFactory(ApiFactory.UnreachableDatabase, _database.System, _clock, new Dictionary<string, string> { ["PublicFigures:Enabled"] = "true" });
        Assert.Equal(50, (await ReadAsync(Anyone(api))).GetProperty("arrivals").GetInt32());
    }

    [Fact]
    public async Task When_it_fails_the_last_answer_stays_for_a_day_and_the_next_try_waits()
    {
        await DayAsync("S01", "2026-12-07", 50);
        await using var api = Api();
        var anyone = Anyone(api);
        await ReadAsync(anyone);
        await DayAsync("S02", "2026-12-07", 50);
        await Sql.ExecuteAsync(_database.Superuser, "alter table trial.site_day_summary rename to away");
        _clock.Now += TimeSpan.FromMinutes(61);
        Assert.Equal(50, (await ReadAsync(anyone)).GetProperty("arrivals").GetInt32());

        await Sql.ExecuteAsync(_database.Superuser, "alter table trial.away rename to site_day_summary");
        Assert.Equal(50, (await ReadAsync(anyone)).GetProperty("arrivals").GetInt32());
        _clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal(100, (await ReadAsync(anyone)).GetProperty("arrivals").GetInt32());

        await Sql.ExecuteAsync(_database.Superuser, "alter table trial.site_day_summary rename to away");
        _clock.Now += TimeSpan.FromHours(25);
        using var none = await anyone.GetAsync(Url, Cancel);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "no-store"), (none.StatusCode, none.Headers.CacheControl?.ToString()));
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff::9", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7", true)]
    [InlineData("203.0.113.7", "203.0.113.8", false)]
    public void Addresses_of_one_customer_count_as_one(string one, string other, bool same) =>
        Assert.Equal(same, TriageHub.BuildingBlocks.Platform.RateLimits.Network(IPAddress.Parse(one)) == TriageHub.BuildingBlocks.Platform.RateLimits.Network(IPAddress.Parse(other)));

    [Fact]
    public async Task Without_any_data_it_answers_with_empty_weeks()
    {
        await using var api = Api();
        var body = await ReadAsync(Anyone(api));
        Assert.All(Weeks(body), Assert.Null);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("arrivals").ValueKind);
    }

    [Fact]
    public async Task It_is_computed_once_an_hour_and_may_be_kept_but_carries_no_cookie()
    {
        await DayAsync("S01", "2026-12-07", 50);
        await using var api = Api();
        var anyone = Anyone(api);
        using var first = await anyone.GetAsync(Url, Cancel);
        Assert.Equal("public, max-age=3600", first.Headers.CacheControl?.ToString());
        Assert.False(first.Headers.Contains("Set-Cookie"));

        await DayAsync("S02", "2026-12-07", 50);
        Assert.Equal(50, (await ReadAsync(anyone)).GetProperty("arrivals").GetInt32());
        _clock.Now += TimeSpan.FromMinutes(61);
        Assert.Equal(100, (await ReadAsync(anyone)).GetProperty("arrivals").GetInt32());

        // Every other answer stays out of every cache, a refusal of this address too.
        Assert.Equal("no-store", (await anyone.GetAsync("/api/v1/session", Cancel)).Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Its_limit_is_its_own_and_leaves_sign_in_alone()
    {
        await using var api = Api(("RateLimits:PublicPerMinute", "3"), ("RateLimits:IpPerMinute", "2"));
        var anyone = Anyone(api);
        for (var i = 0; i < 3; i++)
        {
            (await anyone.GetAsync(Url, Cancel)).EnsureSuccessStatusCode();
        }

        using var refused = await anyone.GetAsync(Url, Cancel);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("no-store", refused.Headers.CacheControl?.ToString());
        Assert.True(refused.Headers.Contains("Retry-After"));
        // The limit of sign-in and pairing, two a minute here, is still untouched.
        var browser = new Browser(anyone, _clock);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await browser.PostAsync("/api/v1/devices/enrol", new { code = "NOPE-NOPE" })).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await browser.PostAsync("/api/v1/devices/enrol", new { code = "NOPE-NOPE" })).StatusCode);
    }

    [Fact]
    public async Task Rows_that_are_not_generated_are_not_called_demo_data()
    {
        await DayAsync("S01", "2026-12-07", 50, synthetic: false);
        await using var api = Api();
        Assert.False((await ReadAsync(Anyone(api))).GetProperty("isDemo").GetBoolean());
    }
}
