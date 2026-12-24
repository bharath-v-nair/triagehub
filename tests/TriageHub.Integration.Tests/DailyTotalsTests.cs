using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.Modules.Trial.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>The nightly job behind the "typical day" (ADR 0039): right figures, missed nights, two runs, two servers.</summary>
public sealed class DailyTotalsTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset NextNight = new(2026, 11, 11, 1, 0, 0, TimeSpan.FromHours(5.5));
    private const string Figures = "arrivals || ',' || triaged || ',' || complete || ',' || retriage_due || ',' || retriage_on_time || ',' || door_to_triage_minutes::text";

    [Theory]
    [InlineData(null, "2026-11-10T00:10+05:30", true)]
    [InlineData("2026-11-09T01:04+05:30", "2026-11-10T00:59+05:30", false)]
    [InlineData("2026-11-09T01:04+05:30", "2026-11-10T01:00+05:30", true)]
    [InlineData("2026-11-10T01:01+05:30", "2026-11-10T23:00+05:30", false)]
    [InlineData("2026-11-07T01:01+05:30", "2026-11-10T00:30+05:30", true)] // slept for days
    public void It_is_due_once_after_one_at_night(string? last, string now, bool due) =>
        Assert.Equal(due, NightlyTotals.IsDue(last is null ? null : DateTimeOffset.Parse(last, null), DateTimeOffset.Parse(now, null)));

    [Fact]
    public async Task A_day_keeps_the_overviews_figures_when_it_closes_and_a_second_run_changes_nothing()
    {
        await LoadAsync(clear: true);
        var response = await (await CentralAsync()).GetAsync("/api/v1/overview/sites");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sites = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).GetProperty("sites");

        env.Clock.Now = NextNight.ToUniversalTime();
        // Every closed day that has a visit gets its row: the job was never run before, as after many missed nights.
        Assert.Equal(await NumberAsync($"select count(*) from (select distinct site_id, {Day} from registration.arrival where not is_training) d"), (long?)await FillAsync());
        foreach (var site in sites.EnumerateArray())
        {
            var today = site.GetProperty("today");
            var row = $"from trial.site_day_summary where site_id = '{site.GetProperty("siteId").GetGuid()}' and day = '2026-11-10'";
            Assert.Equal(today.GetProperty("arrivals").GetInt64(), await NumberAsync($"select arrivals {row}"));
            Assert.Equal(today.GetProperty("triaged").GetInt64(), await NumberAsync($"select triaged {row}"));
            Assert.Equal(today.GetProperty("doorToTriageMinutes").GetInt64(), await NumberAsync(
                $"select min(m) from (select m - 1 as m, sum(n) over (order by m) as run, sum(n) over () as total from trial.site_day_summary s, unnest(s.door_to_triage_minutes) with ordinality u(n, m) where s.site_id = '{site.GetProperty("siteId").GetGuid()}' and s.day = '2026-11-10') x where 2 * run >= total"));
        }

        Assert.Equal(0, await NumberAsync("select count(*) from trial.site_day_summary where cardinality(door_to_triage_minutes) <> 241 or triaged <> (select sum(n) from unnest(door_to_triage_minutes) n)"));
        Assert.Equal(0, await NumberAsync("select count(*) from trial.site_day_summary where day >= '2026-11-11' or is_synthetic"));
        Assert.Equal(0, await FillAsync());
    }

    [Fact]
    public async Task Complete_records_and_re_triage_agree_with_the_research_copy()
    {
        await LoadAsync(clear: true);
        env.Clock.Now = NextNight.ToUniversalTime();
        await FillAsync();
        await env.Api.Services.GetRequiredService<TriageHub.Modules.Research.Internal.ReportingCopy>().RefreshAsync("nightly", null, TestContext.Current.CancellationToken);

        const string Ours = "select sum(complete) || ',' || sum(retriage_due) || ',' || sum(retriage_on_time) from trial.site_day_summary";
        const string Copy = """
            select count(*) filter (where disposition is not distinct from 'brought_dead' or (respiratory_rate is not null and spo2 is not null and heart_rate is not null
                     and systolic_bp is not null and (temperature_c is not null or temperature_not_measured)))
                   || ',' || sum(retriage_due) || ',' || sum(retriage_on_time)
              from analytics.research_visit where day < '2026-11-11'
            """;
        var ours = await env.ScalarAsync(Ours);
        Assert.DoesNotContain(",0", ours, StringComparison.Ordinal);
        Assert.Equal(await env.ScalarAsync(Copy), ours);
    }

    [Fact]
    public async Task Late_data_corrects_the_last_days_only_and_generated_history_is_never_replaced()
    {
        await LoadAsync(clear: true);
        env.Clock.Now = NextNight.ToUniversalTime();
        await FillAsync();
        var right = await RowAsync("2026-11-09");
        // As if the job had run before an offline tablet sent its triages; and an old day; and a generated day.
        const string Wrong = "set arrivals = 1, triaged = 0, complete = 0, retriage_due = 0, retriage_on_time = 0";
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            update trial.site_day_summary {Wrong} where day in ('2026-11-09', '2026-10-20');
            update trial.site_day_summary {Wrong}, is_synthetic = true where day = '2026-11-08';
            delete from trial.site_day_summary where day = '2026-10-21';
            """);
        Assert.True(await FillAsync() > 0);
        Assert.Equal(right, await RowAsync("2026-11-09"));
        Assert.NotEqual("", await RowAsync("2026-10-21"));
        Assert.StartsWith("1,0,0,0,0,", await RowAsync("2026-10-20"), StringComparison.Ordinal);
        Assert.StartsWith("1,0,0,0,0,", await RowAsync("2026-11-08"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_one_server_runs_it_at_a_time()
    {
        await LoadAsync(clear: false);
        await using var other = new NpgsqlConnection(env.Database.Superuser);
        await other.OpenAsync(TestContext.Current.CancellationToken);
        await using var hold = new NpgsqlCommand("select pg_advisory_lock(hashtext('trial.daily_totals'))", other);
        await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        Assert.Null(await FillAsync());
    }

    private const string Day = "(arrived_at at time zone 'Asia/Kolkata')::date";

    /// <summary>Generated visits of four months and of today; <paramref name="clear"/> takes away the ready-made totals.</summary>
    private async Task LoadAsync(bool clear)
    {
        env.Clock.Now = Now.ToUniversalTime();
        if (await Sql.CountAsync(env.Database.Superuser, "registration.arrival") == 0)
        {
            await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Now, env.Database.System, poolSize: 2);
            await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
        }

        if (clear)
        {
            await Sql.ExecuteAsync(env.Database.Superuser, "delete from trial.site_day_summary");
        }
    }

    private Task<int?> FillAsync() => env.Api.Services.GetRequiredService<DailyTotals>().FillAsync(TestContext.Current.CancellationToken);

    private async Task<long> NumberAsync(string sql) => long.Parse(await env.ScalarAsync(sql), System.Globalization.CultureInfo.InvariantCulture);

    private Task<string> RowAsync(string day) => env.ScalarAsync($"select {Figures} from trial.site_day_summary where site_id = '{SessionEnvironment.Site1}' and day = '{day}'");

    private async Task<Browser> CentralAsync()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(Now))).StatusCode);
        return browser;
    }
}
