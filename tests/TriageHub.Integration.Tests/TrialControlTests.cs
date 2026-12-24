using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>S11 trial control (ADR 0034): the locked plan stays, a change counts only after a second person approves it.</summary>
public sealed class TrialControlTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    // 10 Dec 2026, 14:00 IST.
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public async Task A_new_planned_date_counts_only_after_a_second_person_approves_and_the_locked_plan_stays()
    {
        var site = await SiteAsync(switchOn: "2026-12-28");
        var (coordinator, pi) = (await CentralAsync("Coordinator"), await CentralAsync("PI"));
        var id = await AskAsync(coordinator, site, "plan", "2027-01-04", "site_not_ready");

        Assert.Equal(("2026-12-28", "2026-12-28", "control"), await DatesAsync(pi, site)); // asked is not approved
        Assert.Equal("second_person", await CodeAsync(await DecideAsync(coordinator, id, "approve"), HttpStatusCode.Forbidden));
        Assert.Equal("already_pending", await CodeAsync(await PostChangeAsync(pi, site, "plan", "2027-01-05", "site_not_ready"), HttpStatusCode.Conflict));

        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(pi, id, "approve")).StatusCode);
        Assert.Equal(("2026-12-28", "2027-01-04", "control"), await DatesAsync(pi, site));
        Assert.Equal(7, (await SiteRowAsync(pi, site)).GetProperty("daysFromPlan").GetInt32());
        Assert.Equal("already_decided", await CodeAsync(await DecideAsync(pi, id, "reject"), HttpStatusCode.Conflict));

        // Both steps are audited with codes; the locked plan row did not move.
        Assert.Equal("insert,trial.change_decided", await ScalarAsync<string>(
            $"select string_agg(action, ',' order by action) from audit.audit_log where entity_id = '{id}' and actor_id is not null and site_id = '{site}'"));
        Assert.Equal(new DateOnly(2026, 12, 28), await ScalarAsync<DateOnly>($"select planned_starts_on from trial.site_mode_period where site_id = '{site}' and planned_mode = 'triagehub'"));
    }

    [Fact]
    public async Task A_passed_planned_day_is_due_until_the_actual_switch_is_approved_and_then_the_plan_is_closed()
    {
        var site = await SiteAsync(switchOn: "2026-12-07");
        var (coordinator, pi) = (await CentralAsync("Coordinator"), await CentralAsync("PI"));
        Assert.Equal("due", (await DatesAsync(pi, site)).State);
        var move = await AskAsync(coordinator, site, "plan", "2026-12-20", "technical_problem");
        var actual = await AskAsync(coordinator, site, "actual", "2026-12-09", "technical_problem");
        Assert.Equal("due", (await DatesAsync(pi, site)).State);

        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(pi, actual, "approve")).StatusCode);
        var row = await SiteRowAsync(pi, site);
        Assert.Equal(("triagehub", "2026-12-09", 2), (row.GetProperty("state").GetString(), row.GetProperty("switchedOn").GetString(), row.GetProperty("daysFromPlan").GetInt32()));
        Assert.Equal("already_switched", await CodeAsync(await DecideAsync(pi, move, "approve"), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(coordinator, move, "withdraw")).StatusCode);
        Assert.Equal("already_switched", await CodeAsync(await PostChangeAsync(pi, site, "plan", "2026-12-20", "technical_problem"), HttpStatusCode.Conflict));
        await AskAsync(pi, site, "actual", "2026-12-08", "date_correction"); // a wrong date is corrected by a new request
    }

    [Theory]
    [InlineData("plan", "2026-12-10", "site_not_ready", null)] // today is not after today
    [InlineData("plan", "2027-01-04", "as_planned", null)] // a move needs its reason
    [InlineData("plan", "2026-12-28", "site_not_ready", null)] // the date already in force
    [InlineData("plan", "2027-07-01", "site_not_ready", null)] // after the trial ends
    [InlineData("actual", "2026-06-30", "as_planned", null)] // before it started
    [InlineData("plan", null, "site_not_ready", null)]
    [InlineData("actual", null, "as_planned", null)]
    [InlineData("actual", "2026-12-11", "as_planned", null)] // a switch cannot have happened tomorrow
    [InlineData("actual", "2026-12-09", "other", " ")] // other needs words
    [InlineData("actual", "2026-12-09", "because", null)]
    [InlineData("mode", "2026-12-09", "as_planned", null)]
    public async Task A_change_that_makes_no_sense_is_refused(string kind, string? date, string reason, string? note)
    {
        var site = await SiteAsync(switchOn: "2026-12-28");
        Assert.Equal("invalid_change", await CodeAsync(await PostChangeAsync(await CentralAsync("PI"), site, kind, date, reason, note), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_plan_move_and_the_actual_switch_approved_at_the_same_moment_never_both_count()
    {
        var (coordinator, pi) = (await CentralAsync("Coordinator"), await CentralAsync("PI"));
        for (var round = 0; round < 5; round++)
        {
            var site = await SiteAsync(switchOn: "2026-12-07");
            var move = await AskAsync(coordinator, site, "plan", "2026-12-20", "technical_problem");
            var actual = await AskAsync(pi, site, "actual", "2026-12-09", "technical_problem");
            await Task.WhenAll(DecideAsync(pi, move, "approve"), DecideAsync(coordinator, actual, "approve"));
            // Whichever came first, the plan never moved after the switch was on record.
            Assert.Equal(0L, await ScalarAsync<long>($"""
                select count(*) from trial.schedule_change p join trial.schedule_change a using (site_id)
                 where site_id = '{site}' and p.kind = 'plan' and a.kind = 'actual' and p.status = 'approved' and a.status = 'approved' and p.decided_at > a.decided_at
                """));
            Assert.Equal("triagehub", (await DatesAsync(pi, site)).State);
        }
    }

    [Fact]
    public async Task Today_is_the_day_in_India_and_the_transition_moves_with_the_plan()
    {
        var site = await SiteAsync(switchOn: "2026-12-28");
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            update trial.site_mode_period set planned_ends_on = '2026-12-13' where site_id = '{site}' and period_index = 0;
            update trial.site_mode_period set period_index = 2 where site_id = '{site}' and period_index = 1;
            insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values ('{site}', 1, 'transition', '2026-12-14', '2026-12-27', true);
            """);
        var night = new DateTimeOffset(2026, 12, 14, 0, 30, 0, TimeSpan.FromHours(5.5)); // still 13 Dec in UTC
        var (coordinator, pi) = (await CentralAsync("Coordinator", night), await CentralAsync("PI", night));
        Assert.Equal("transition", (await DatesAsync(pi, site)).State);
        Assert.Equal("invalid_change", await CodeAsync(await PostChangeAsync(pi, site, "plan", "2026-12-14", "site_not_ready"), HttpStatusCode.BadRequest));
        Assert.Equal(HttpStatusCode.OK, (await DecideAsync(pi, await AskAsync(coordinator, site, "plan", "2027-01-27", "site_not_ready"), "approve")).StatusCode);
        Assert.Equal("control", (await DatesAsync(pi, site)).State);
        await AskAsync(pi, site, "actual", "2026-12-14", "as_planned");
    }

    [Theory]
    [InlineData("Biostatistician", HttpStatusCode.OK)]
    [InlineData("FieldCoordinator", HttpStatusCode.OK)]
    [InlineData("Analyst", HttpStatusCode.Forbidden)]
    [InlineData("Admin", HttpStatusCode.Forbidden)]
    public async Task Only_the_coordinator_and_the_pi_change_the_schedule(string role, HttpStatusCode read)
    {
        var site = await SiteAsync(switchOn: "2026-12-28");
        var browser = await CentralAsync(role);
        Assert.Equal(read, (await browser.GetAsync("/api/v1/trial/control")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostChangeAsync(browser, site, "plan", "2027-01-04", "site_not_ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(browser, Guid.NewGuid(), "approve")).StatusCode);
    }

    [Fact]
    public async Task The_database_itself_keeps_the_second_person_and_the_history()
    {
        var site = await SiteAsync(switchOn: "2026-12-28");
        var id = await AskAsync(await CentralAsync("PI"), site, "plan", "2027-01-04", "staff_shortage");
        const string decide = "decided_at = now(), decided_by_name = 'x'";
        await RefusedAsync(PostgresErrorCodes.CheckViolation, $"update trial.schedule_change set status = 'approved', {decide}, decided_by = requested_by where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, $"update trial.schedule_change set to_date = '2027-02-01' where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, $"update trial.schedule_change set note = 'x', status = 'rejected', {decide}, decided_by = gen_random_uuid() where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.InsufficientPrivilege, $"delete from trial.schedule_change where id = '{id}'");
        await Sql.ExecuteAsync(env.Database.Superuser, $"update trial.schedule_change set status = 'rejected', {decide}, decided_by = gen_random_uuid() where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, $"update trial.schedule_change set status = 'approved' where id = '{id}'");
    }

    private async Task RefusedAsync(string sqlState, string sql) =>
        Assert.Equal(sqlState, (await Assert.ThrowsAsync<PostgresException>(() =>
            Sql.ExecuteAsync(env.Database.System, $"begin; select set_config('app.scope', 'system', true); {sql}; commit"))).SqlState);

    private Task<T> ScalarAsync<T>(string sql) => Sql.ScalarAsync<T>(env.Database.Superuser, sql);

    /// <summary>A site of this test's own, control until <paramref name="switchOn"/>.</summary>
    private async Task<Guid> SiteAsync(string switchOn)
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into trial.site (id, code, name, is_lead, timezone) values ('{id}', 'T{id.ToString("N")[20..]}', 'Test site', false, 'Asia/Kolkata');
            insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values
              ('{id}', 0, 'control', '2026-07-01', date '{switchOn}' - 1, true), ('{id}', 1, 'triagehub', '{switchOn}', '2027-06-30', true);
            """);
        return id;
    }

    private async Task<Browser> CentralAsync(string role, DateTimeOffset? at = null)
    {
        var now = at ?? Now;
        env.Clock.Now = now.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(now))).StatusCode);
        return browser;
    }

    private static Task<HttpResponseMessage> PostChangeAsync(Browser browser, Guid siteId, string kind, string? date, string reason, string? note = null) =>
        browser.PostAsync("/api/v1/trial/changes", new { siteId, kind, date, reason, note });

    private static async Task<Guid> AskAsync(Browser browser, Guid site, string kind, string date, string reason)
    {
        var response = await PostChangeAsync(browser, site, kind, date, reason);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DecideAsync(Browser browser, Guid id, string decision) =>
        browser.PostAsync($"/api/v1/trial/changes/{id}/decision", new { decision });

    private static async Task<JsonElement> SiteRowAsync(Browser browser, Guid site) =>
        (await Browser.JsonAsync(await browser.GetAsync("/api/v1/trial/control"))).GetProperty("sites").EnumerateArray().Single(s => s.GetProperty("siteId").GetGuid() == site);

    private static async Task<(string? Locked, string? Now, string? State)> DatesAsync(Browser browser, Guid site)
    {
        var row = await SiteRowAsync(browser, site);
        return (row.GetProperty("lockedPlan").GetString(), row.GetProperty("planNow").GetString(), row.GetProperty("state").GetString());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty("code").GetString();
    }
}
