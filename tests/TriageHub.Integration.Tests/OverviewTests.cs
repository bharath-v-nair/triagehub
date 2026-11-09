using System.Net;
using System.Text.Json;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// S8 seven-site overview (step 1.11, <c>GET /overview/sites</c>): per site the trial mode, today's figures read live, the last
/// 7 days from the daily rollups, and the stepped-wedge cells. Aggregates only; central roles only (ADR 0006).
/// </summary>
public sealed class OverviewTests(SessionEnvironment env, PostgresFixture postgres) : IClassFixture<SessionEnvironment>
{
    // 14:00 IST on a day in the middle of the synthetic wedge: S01–S04 on TriageHub, S05–S07 still control.
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateOnly Today = new(2026, 11, 10);
    private const string ViewAudits = "select count(*) from audit.audit_log where action = 'record.view' and entity = 'trial.overview'";

    [Fact]
    public async Task A_coordinator_sees_every_site_with_its_mode_todays_figures_and_the_wedge()
    {
        await LoadDemoAsync();
        var coordinator = await CentralAsync("Coordinator");
        var audited = await ScalarAsync(ViewAudits);
        var overview = await Json(await coordinator.GetAsync("/api/v1/overview/sites"));
        Assert.Equal(audited + 1, await ScalarAsync(ViewAudits));

        Assert.Equal("2026-11-10", overview.GetProperty("today").GetString());
        Assert.Equal(4, overview.GetProperty("currentPeriod").GetInt32());
        Assert.Equal(8, overview.GetProperty("periods").GetArrayLength());
        var sites = overview.GetProperty("sites").EnumerateArray().ToList();
        Assert.Equal(["S01", "S02", "S03", "S04", "S05", "S06", "S07"], sites.Select(s => s.GetProperty("code").GetString()));

        foreach (var (site, n) in sites.Select((s, i) => (s, i + 1)))
        {
            var id = site.GetProperty("siteId").GetGuid();
            Assert.Equal(n <= 4 ? "triagehub" : "control", site.GetProperty("mode").GetString());
            Assert.Equal(new DateOnly(2026, 7, 1).AddDays(30 * n).ToString("yyyy-MM-dd"), site.GetProperty("switchesOn").GetString());

            // Today, live from the rows: the count and the medians match an independent query.
            var today = site.GetProperty("today");
            Assert.Equal(await ScalarAsync($"select count(*) from registration.arrival where site_id = '{id}' and {TodayFilter}"), today.GetProperty("arrivals").GetInt64());
            Assert.True(today.GetProperty("arrivals").GetInt64() > 0);
            Assert.Equal((n, "triage", await MedianAsync(id, "t.clinical_at", "join triage.triage t on t.arrival_id = a.id and t.seq = 1")), (n, "triage", Number(today, "doorToTriageMinutes")));
            // Not yet triaged or seen stays out of the medians (never counted as a 0-minute wait).
            Assert.Equal(await ScalarAsync($"select count(*) from registration.arrival a join triage.triage t on t.arrival_id = a.id and t.seq = 1 where a.site_id = '{id}' and {TodayFilterOf("a")}"), today.GetProperty("triaged").GetInt64());
            Assert.Equal(await ScalarAsync($"select count(*) from registration.arrival a join triage.arrival_state s on s.arrival_id = a.id and s.first_doctor_at is not null where a.site_id = '{id}' and {TodayFilterOf("a")}"), today.GetProperty("seenByDoctor").GetInt64());
            Assert.True(today.GetProperty("seenByDoctor").GetInt64() < today.GetProperty("arrivals").GetInt64());
            Assert.Equal((n, "doctor", await MedianAsync(id, "s.first_doctor_at", "join triage.arrival_state s on s.arrival_id = a.id and s.first_doctor_at is not null")), (n, "doctor", Number(today, "doorToDoctorMinutes")));

            // The last 7 closed days, from the rollups.
            var week = site.GetProperty("last7Days");
            var weekFilter = $"trial.site_day_summary where site_id = '{id}' and day between '{Today.AddDays(-7):yyyy-MM-dd}' and '{Today.AddDays(-1):yyyy-MM-dd}'";
            Assert.Equal(await ScalarAsync($"select sum(arrivals) from {weekFilter}"), week.GetProperty("arrivals").GetInt64());
            Assert.Equal(await ScalarAsync($"select sum(complete) from {weekFilter}"), week.GetProperty("complete").GetInt64());
            Assert.Equal(await ScalarAsync($"select sum(retriage_on_time) from {weekFilter}"), week.GetProperty("retriageOnTime").GetInt64());

            // The wedge: site n is on TriageHub from period n; past and current periods carry counts, planned ones none.
            var cells = site.GetProperty("periods").EnumerateArray().ToList();
            Assert.Equal(8, cells.Count);
            foreach (var (cell, k) in cells.Select((c, k) => (c, k)))
            {
                Assert.Equal(k >= n ? "triagehub" : "control", cell.GetProperty("mode").GetString());
                Assert.Equal(k < 4 ? "past" : k == 4 ? "current" : "planned", cell.GetProperty("state").GetString());
                Assert.Equal(k > 4, cell.GetProperty("arrivals").ValueKind == JsonValueKind.Null);
            }

            var current = cells[4].GetProperty("arrivals").GetInt64();
            Assert.Equal(await ScalarAsync($"select sum(arrivals) from trial.site_day_summary where site_id = '{id}' and day >= '2026-10-29' and day < '{Today:yyyy-MM-dd}'")
                + today.GetProperty("arrivals").GetInt64(), current);

            // The invented trial effect shows: control periods wait longer for triage than TriageHub periods.
            var control = Number(cells[0], "doorToTriageMinutes")!.Value;
            Assert.InRange(control, 15, 35);
            if (n <= 3)
            {
                Assert.InRange(Number(cells[3], "doorToTriageMinutes")!.Value, 5, 18);
            }
        }

        Assert.Empty(FieldNames(overview).Intersect(["patientId", "displayName", "uhid", "phone", "token", "arrivalId"]));
    }

    [Theory]
    [InlineData("Nurse")]
    [InlineData("Doctor")]
    [InlineData("DEO")]
    [InlineData("HospitalManager")]
    [InlineData("Admin")]
    public async Task A_site_role_cannot_open_the_overview(string role)
    {
        env.Clock.Now = Now.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);

        var response = await browser.GetAsync("/api/v1/overview/sites");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("PI")]
    [InlineData("Admin")]
    public async Task Other_central_roles_can_open_it(string role) =>
        Assert.Equal(HttpStatusCode.OK, (await (await CentralAsync(role)).GetAsync("/api/v1/overview/sites")).StatusCode);

    [Fact]
    public async Task Without_a_session_there_is_no_overview()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/overview/sites")).StatusCode);
    }

    [Fact]
    public async Task The_schedule_and_the_rollups_are_site_isolated_and_read_only_for_the_app()
    {
        // Its own database: these rows would otherwise add a period column to the other tests' overview.
        var database = await postgres.CreateDatabaseAsync("overview_rls", migrateAndSeed: true);
        var day = new DateOnly(2040, 1, 1).AddDays(Random.Shared.Next(0, 20_000));
        var period = Random.Shared.Next(1000, 1_000_000);
        await Sql.ExecuteAsync(database.Superuser, $"""
            insert into trial.site_day_summary (site_id, day, site_mode, arrivals, triaged, complete, retriage_due, retriage_on_time, door_to_triage_minutes, is_synthetic)
            values ('{SessionEnvironment.Site1}', '{day:yyyy-MM-dd}', 'control', 3, 3, 3, 1, 1, array[0,3], false),
                   ('{SessionEnvironment.Site2}', '{day:yyyy-MM-dd}', 'control', 4, 4, 4, 0, 0, array[0,4], false);
            insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic)
            values ('{SessionEnvironment.Site1}', {period}, 'control', '{day:yyyy-MM-dd}', '{day:yyyy-MM-dd}', false),
                   ('{SessionEnvironment.Site2}', {period}, 'control', '{day:yyyy-MM-dd}', '{day:yyyy-MM-dd}', false);
            """);

        foreach (var table in new[] { $"trial.site_day_summary where day = '{day:yyyy-MM-dd}'", $"trial.site_mode_period where period_index = {period}" })
        {
            Assert.Equal(1L, await Sql.CountAsync(database.App, table, Sql.SiteScope(SessionEnvironment.Site1)));
            Assert.Equal(2L, await Sql.CountAsync(database.App, table, ("app.scope", "all")));
            Assert.Equal(0L, await Sql.CountAsync(database.App, table));
        }

        await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<object>(database.App,
            $"update trial.site_day_summary set arrivals = 0 where day = '{day:yyyy-MM-dd}' returning 1", Sql.SiteScope(SessionEnvironment.Site1)));
    }

    private const string TodayFilter = "arrived_at >= '2026-11-10T00:00+05:30' and arrived_at < '2026-11-11T00:00+05:30' and not is_training";

    private static string TodayFilterOf(string alias) =>
        $"{alias}.arrived_at >= '2026-11-10T00:00+05:30' and {alias}.arrived_at < '2026-11-11T00:00+05:30' and not {alias}.is_training";

    private async Task LoadDemoAsync()
    {
        env.Clock.Now = Now.ToUniversalTime();
        await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
    }

    private async Task<Browser> CentralAsync(string role)
    {
        env.Clock.Now = Now.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(Now))).StatusCode);
        return browser;
    }

    private async Task<long> ScalarAsync(string sql) => Convert.ToInt64(await Sql.ScalarAsync<object>(env.Database.Superuser, sql));

    /// <summary>The lower median of whole minutes from arrival to <paramref name="at"/>, as <c>percentile_disc</c> gives it.</summary>
    private async Task<int?> MedianAsync(Guid site, string at, string join)
    {
        var value = await Sql.ScalarAsync<object>(env.Database.Superuser, $"""
            select percentile_disc(0.5) within group (order by least(greatest(floor(extract(epoch from {at} - a.arrived_at) / 60), 0), 240)::int)
              from registration.arrival a {join}
             where a.site_id = '{site}' and {TodayFilterOf("a")}
            """);
        return value is DBNull or null ? null : Convert.ToInt32(value);
    }

    private static int? Number(JsonElement element, string name) =>
        element.GetProperty(name).ValueKind == JsonValueKind.Null ? null : element.GetProperty(name).GetInt32();

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static IEnumerable<string> FieldNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => FieldNames(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(FieldNames),
        _ => [],
    };
}
