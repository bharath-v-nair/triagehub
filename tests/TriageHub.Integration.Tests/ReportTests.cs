using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.Modules.Reporting.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>S16 reports (ADR 0040): made once, revised when late data arrives, never changed, each hospital's own.</summary>
public sealed class ReportTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateOnly Today = new(2026, 11, 10); // a Tuesday

    [Fact]
    public void The_due_periods_are_closed_and_whole()
    {
        var due = ReportPeriod.Due(Today);
        Assert.Equal(new ReportPeriod("daily", new(2026, 11, 9), new(2026, 11, 9)), due[0]);
        Assert.Contains(new ReportPeriod("weekly", new(2026, 11, 2), new(2026, 11, 8)), due);
        Assert.Contains(new ReportPeriod("monthly", new(2026, 10, 1), new(2026, 10, 31)), due);
        Assert.Contains(new ReportPeriod("funder", new(2026, 9, 1), new(2026, 9, 30)), due);
        Assert.All(due, p => Assert.True(p.To < Today));
        // On a Monday the week that ended yesterday is due; on a Sunday the running week is not.
        Assert.Contains(ReportPeriod.Due(new(2026, 11, 9)), p => p is { Kind: "weekly", To.Day: 8 });
        Assert.DoesNotContain(ReportPeriod.Due(new(2026, 11, 8)), p => p is { Kind: "weekly", To.Day: 8 });
    }

    [Theory]
    [InlineData(null, "2026-11-10T05:00+05:30", true)]
    [InlineData("2026-11-09T06:04+05:30", "2026-11-10T05:59+05:30", false)]
    [InlineData("2026-11-09T06:04+05:30", "2026-11-10T06:00+05:30", true)]
    [InlineData("2026-11-10T06:01+05:30", "2026-11-10T23:00+05:30", false)]
    [InlineData("2026-11-07T06:01+05:30", "2026-11-10T02:00+05:30", true)] // slept for days
    public void The_morning_look_is_due_once_after_six(string? last, string now, bool due) =>
        Assert.Equal(due, MorningReports.IsDue(last is null ? null : DateTimeOffset.Parse(last, null), DateTimeOffset.Parse(now, null)));

    [Fact]
    public void A_report_shows_a_visit_as_it_stood_at_six_the_next_morning()
    {
        var day = new ReportPeriod("daily", new(2026, 11, 9), new(2026, 11, 9));
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 6, 0, 0, TimeSpan.FromHours(5.5)), day.JudgedAt);
        var arrived = day.JudgedAt.AddHours(-8);
        Visit Seen(DateTimeOffset doctor, DateTimeOffset decided) => new(arrived, false, "green", "green", arrived.AddMinutes(5), doctor, "discharged", decided, false, "green", decided);

        // Care after 06:00 does not change yesterday's report: both visits read the same.
        var later = Seen(day.JudgedAt.AddMinutes(1), day.JudgedAt.AddHours(2)).AsAt(day.JudgedAt);
        Assert.Equal(later, new Visit(arrived, false, "green", "green", arrived.AddMinutes(5), null, null, null, false, "green", null) with { DecidedAt = later.DecidedAt });
        var before = Seen(day.JudgedAt.AddHours(-1), day.JudgedAt.AddMinutes(-1));
        Assert.Equal(before, before.AsAt(day.JudgedAt));

        // The decision was made in time, and the patient left the ED later.
        var waiting = before with { EndedAt = day.JudgedAt.AddHours(3) };
        Assert.Equal(("discharged", null), (waiting.AsAt(day.JudgedAt).Disposition, waiting.AsAt(day.JudgedAt).EndedAt));
    }

    [Fact]
    public async Task Reports_are_made_once_match_the_rows_and_get_a_revision_only_for_late_data()
    {
        await LoadAsync();
        // The rollup's total stands for the day; the rows give the detail.
        var daily = await OneAsync("daily", "2026-11-09");
        Assert.Equal(await Rollup("sum(arrivals)", "day = '2026-11-09'"), Number(daily, "arrivals"));
        var rows = await Rows("2026-11-09", "2026-11-10");
        Assert.InRange(rows, 1, Number(daily, "arrivals") - 1);
        Assert.Equal(rows, Number(daily.GetProperty("figures"), "arrivals"));
        Assert.Equal(JsonValueKind.Null, daily.GetProperty("stayedOver24h").ValueKind);
        var month = await OneAsync("monthly", "2026-10-01");
        Assert.Equal(31, month.GetProperty("days").GetArrayLength());
        Assert.Equal(await Rollup("sum(arrivals)", "day between '2026-10-01' and '2026-10-31'"), Number(month, "arrivals"));
        Assert.Equal(await Rollup("sum(retriage_due)", "day between '2026-10-01' and '2026-10-31'"), Number(month.GetProperty("retriage"), "due"));
        Assert.Equal(7, (await FunderAsync()).GetProperty("sites").GetArrayLength());

        // The clock moves, the data does not: nothing new.
        env.Clock.Now = Now.AddHours(3).ToUniversalTime();
        Assert.Equal(0, await MakeAsync());
        Assert.Equal(0L, await Sql.CountAsync(env.Database.Superuser, "reporting.report where revision > 1"));

        // One arrival of yesterday comes in late: its day gets a second revision, and the first one stays. The week and the
        // month of yesterday have not ended.
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            create temp table late as select a.* from registration.arrival a where a.site_id = '{SessionEnvironment.Site1}' and {Between("2026-11-09", "2026-11-10")} limit 1;
            update late set id = gen_random_uuid(), token = 'LATE-1';
            insert into registration.arrival select * from late;
            """);
        Assert.Equal(1, await MakeAsync());
        Assert.Equal("1,2", await env.ScalarAsync($"select string_agg(revision::text, ',' order by revision) from reporting.report where kind = 'daily' and site_id = '{SessionEnvironment.Site1}' and period_from = '2026-11-09'"));
    }

    [Fact]
    public async Task The_inbox_shows_who_opened_and_forwarded_a_report_once()
    {
        await LoadAsync();
        var manager = await SignedInAsync("HospitalManager");
        var list = await Browser.JsonAsync(await manager.GetAsync("/api/v1/reports?kind=weekly"));
        var rows = list.GetProperty("reports").EnumerateArray().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(("weekly", "S01"), (r.GetProperty("kind").GetString(), r.GetProperty("siteCode").GetString())));
        var id = rows[^1].GetProperty("id").GetString();
        Assert.Equal("new", rows[^1].GetProperty("status").GetString());

        // Reading is not a mark: the page sends its own.
        var read = await Browser.JsonAsync(await manager.GetAsync($"/api/v1/reports/{id}"));
        Assert.Empty(read.GetProperty("events").EnumerateArray());
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await manager.PostAsync($"/api/v1/reports/{id}/opened", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await manager.PostAsync($"/api/v1/reports/{id}/forwarded", new { recipient = "dhs" })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsync($"/api/v1/reports/{id}/forwarded", new { recipient = "someone" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsync($"/api/v1/reports/{id}/forwarded", new { recipient = "funder" })).StatusCode);
        var events = (await Browser.JsonAsync(await manager.GetAsync($"/api/v1/reports/{id}"))).GetProperty("events").EnumerateArray().Select(e => e.GetProperty("kind").GetString());
        Assert.Equal(["opened", "forwarded"], events);
        Assert.Equal(2L, await Sql.CountAsync(env.Database.Superuser, $"audit.audit_log where entity = 'reporting.report' and entity_id = '{id}'"));
    }

    [Fact]
    public async Task A_manager_sees_the_own_hospital_only_and_the_coordinator_all()
    {
        await LoadAsync();
        var other = await env.ScalarAsync($"select id from reporting.report where site_id = '{SessionEnvironment.Site2}' limit 1");
        var funder = await env.ScalarAsync("select id from reporting.report where kind = 'funder' limit 1");
        var manager = await SignedInAsync("HospitalManager");
        foreach (var id in new[] { other, funder })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/v1/reports/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsync($"/api/v1/reports/{id}/opened", new { })).StatusCode);
        }

        var coordinator = await env.CentralAsync("Coordinator");
        Assert.Equal(HttpStatusCode.OK, (await coordinator.GetAsync($"/api/v1/reports/{other}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await coordinator.GetAsync($"/api/v1/reports/{funder}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await coordinator.PostAsync($"/api/v1/reports/{funder}/opened", new { })).StatusCode);
        foreach (var role in new[] { "Nurse", "Doctor", "DEO" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await (await SignedInAsync(role)).GetAsync("/api/v1/reports")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await (await env.CentralAsync("Biostatistician")).GetAsync("/api/v1/reports")).StatusCode);
    }

    [Fact]
    public async Task A_report_cannot_be_changed_and_a_changed_one_is_not_shown()
    {
        await LoadAsync();
        var id = await env.ScalarAsync($"select id from reporting.report where site_id = '{SessionEnvironment.Site1}' and kind = 'daily' order by period_from limit 1");
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.System, $"update reporting.report set sha256 = 'x' where id = '{id}'"));
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, $"update reporting.report set sha256 = 'x' where id = '{id}'"));

        // Someone with full rights turns the trigger off.
        await Sql.ExecuteAsync(env.Database.Superuser, $$"""
            set session_replication_role = replica;
            update reporting.report set content = content || '{"arrivals": 1}' where id = '{{id}}';
            """);
        var answer = await (await SignedInAsync("HospitalManager")).GetAsync($"/api/v1/reports/{id}");
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
    }

    private async Task LoadAsync()
    {
        env.Clock.Now = Now.ToUniversalTime();
        if (await Sql.CountAsync(env.Database.Superuser, "registration.arrival") == 0)
        {
            // As in the demo: a sample of the closed days' arrivals, and today with the full rollups.
            await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Now, env.Database.System, poolSize: 2);
            await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
        }

        if (await Sql.CountAsync(env.Database.Superuser, "reporting.report") == 0)
        {
            Assert.True(await MakeAsync() > 0);
        }
    }

    private Task<int?> MakeAsync() => env.Api.Services.GetRequiredService<ReportMaker>().MakeAsync(Today, TestContext.Current.CancellationToken);

    private static string Between(string from, string to) => $"a.arrived_at >= '{from}T00:00+05:30' and a.arrived_at < '{to}T00:00+05:30' and not a.is_training";

    private Task<long> Rows(string from, string to) => Sql.CountAsync(env.Database.Superuser, $"registration.arrival a where a.site_id = '{SessionEnvironment.Site1}' and {Between(from, to)}");

    private async Task<long> Rollup(string what, string where) =>
        long.Parse(await env.ScalarAsync($"select {what} from trial.site_day_summary where site_id = '{SessionEnvironment.Site1}' and {where}"), System.Globalization.CultureInfo.InvariantCulture);

    private async Task<JsonElement> OneAsync(string kind, string from) => JsonSerializer.Deserialize<JsonElement>(await env.ScalarAsync(
        $"select content::text from reporting.report where kind = '{kind}' and site_id = '{SessionEnvironment.Site1}' and period_from = '{from}' and revision = 1"));

    private async Task<JsonElement> FunderAsync() => JsonSerializer.Deserialize<JsonElement>(await env.ScalarAsync("select content::text from reporting.report where kind = 'funder' and period_from = '2026-10-01'"));

    private static long Number(JsonElement element, string name) => element.GetProperty(name).GetInt64();

    private async Task<Browser> SignedInAsync(string role)
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }
}
