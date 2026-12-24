using System.Net;
using System.Text.Json;
using TriageHub.Modules.Reporting.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>S9 hospital dashboard (ADR 0039, <c>GET /hospital/today</c>): the manager's own hospital only, counts that match the rows.</summary>
public sealed class HospitalTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private const string Today = "a.arrived_at >= '2026-11-10T00:00+05:30' and a.arrived_at < '2026-11-11T00:00+05:30' and not a.is_training";

    [Fact]
    public async Task The_manager_sees_the_own_hospital_with_figures_that_match_the_rows()
    {
        env.Clock.Now = Now.ToUniversalTime();
        await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
        var body = await Browser.JsonAsync(await (await SignedInAsync("HospitalManager")).GetAsync("/api/v1/hospital/today"));

        Assert.Equal("S01", body.GetProperty("siteCode").GetString());
        var site = $"a.site_id = '{SessionEnvironment.Site1}' and {Today}";
        var arrivals = await CountAsync($"registration.arrival a where {site}");
        Assert.True(arrivals > 0);
        var figures = body.GetProperty("figures");
        Assert.Equal(arrivals, figures.GetProperty("arrivals").GetInt64());
        Assert.Equal(await CountAsync($"registration.arrival a where {site} and exists (select 1 from triage.triage t where t.arrival_id = a.id)"), figures.GetProperty("triaged").GetInt64());
        Assert.Equal(await CountAsync($"registration.arrival a join triage.disposition d on d.arrival_id = a.id where {site}"),
            figures.GetProperty("dispositions").EnumerateObject().Sum(d => d.Value.GetInt64()));

        // Every arrival that was not brought dead has exactly one place in the triage wait.
        var triage = figures.GetProperty("triage");
        Assert.Equal(arrivals - figures.GetProperty("broughtDead").GetInt64(), Number(triage, "within") + Number(triage, "over") + Number(triage, "waiting"));

        // The clock is 14:00: hours up to 14 have a count, later ones none; together they are the day.
        var byHour = body.GetProperty("arrivals");
        var hours = byHour.GetProperty("hours").EnumerateArray().ToList();
        Assert.Equal(24, hours.Count);
        Assert.All(hours, (h, i) => Assert.Equal(i > 14, h.GetProperty("count").ValueKind == JsonValueKind.Null));
        Assert.Equal(arrivals, hours.Take(15).Sum(h => h.GetProperty("count").GetInt64()));

        // The level of a typical day is the rollup's mean, whatever share of the old arrivals the rows still hold.
        var level = await env.ScalarAsync($"select round(avg(arrivals), 1)::text from trial.site_day_summary where site_id = '{SessionEnvironment.Site1}' and day between '2026-10-13' and '2026-11-09'");
        Assert.Equal(double.Parse(level!, System.Globalization.CultureInfo.InvariantCulture), byHour.GetProperty("typicalPerDay").GetDouble(), 0.11);
        Assert.InRange(hours.Sum(h => h.GetProperty("typical").GetDouble()) - byHour.GetProperty("typicalPerDay").GetDouble(), -1.5, 1.5);

        // Everyone who is here is in one of the groups.
        var now = body.GetProperty("now");
        var open = await CountAsync($"triage.arrival_state s join registration.arrival a on a.id = s.arrival_id where a.site_id = '{SessionEnvironment.Site1}' and s.status <> 'closed'");
        var grouped = now.GetProperty("zones").EnumerateArray().Sum(z => Number(z, "here"));
        Assert.Equal(Number(now, "open"), grouped);
        Assert.True(grouped + Number(now, "awaitingDeathConfirmation") + Number(now, "openOver24h") >= open);
        Assert.DoesNotContain("arrivalId", body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("token", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Nurse")]
    [InlineData("Doctor")]
    [InlineData("DEO")]
    public async Task Other_site_roles_cannot_open_it(string role) =>
        Assert.Equal(HttpStatusCode.Forbidden, (await (await SignedInAsync(role)).GetAsync("/api/v1/hospital/today")).StatusCode);

    [Fact]
    public async Task A_central_role_has_no_own_hospital() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await (await env.CentralAsync("Coordinator")).GetAsync("/api/v1/hospital/today")).StatusCode);

    [Theory]
    [InlineData("green", "red", "red")]
    [InlineData("red", "green", "red")]
    [InlineData("green", "incomplete", "yellow")]
    [InlineData("yellow", null, "yellow")]
    [InlineData(null, "red", "red")]
    [InlineData(null, null, null)]
    public void A_wait_is_measured_against_the_more_urgent_zone(string? given, string? rules, string? measured) =>
        Assert.Equal(measured, Targets.Measured(given, rules));

    [Fact]
    public void Waits_are_met_missed_or_still_open_and_leaving_unseen_is_missed()
    {
        var at = Now.AddHours(-3);
        Visit Green(double? doctorAfter, double? leftAfter = null, string rules = "green", bool lwbs = false, DateTimeOffset? arrived = null) => new(arrived ?? at, false, "green", rules,
            (arrived ?? at).AddMinutes(5), doctorAfter is { } d ? at.AddMinutes(d) : null, null, leftAfter is { } l ? at.AddMinutes(l) : null, lwbs);

        var figures = SiteFigures.From(
        [
            Green(120), // on the target: met
            Green(121), // one minute late
            Green(20, rules: "red"), // seen after 20 minutes, but the rules said Red
            Green(null, leftAfter: 30, lwbs: true), // left early, never seen
            Green(null, arrived: Now.AddMinutes(-15)), // waits, inside the target
            Green(null), // waits 3 hours
            new(at, true, "green", "green", null, null, "brought_dead", at, false),
        ], Now);

        Assert.Equal((7, 6, 1, 1), (figures.Arrivals, figures.Triaged, figures.BroughtDead, figures.Lwbs));
        Assert.Equal(new WaitFigure(1, 4, 1, 120), figures.Zones.Single(z => z.Zone == "green").Doctor);
        Assert.Equal(new WaitFigure(6, 0, 0, 5), figures.Triage);
        Assert.Equal(new WaitFigure(0, 0, 0, null), figures.Zones.Single(z => z.Zone == "red").Doctor);
    }

    [Fact]
    public void A_typical_day_counts_the_current_hour_by_its_minutes()
    {
        var typical = new TypicalDay(28, 24, [.. Enumerable.Repeat(1.0, 24)]);
        Assert.Equal(14.5, typical.By(new TimeSpan(14, 30, 0)));
        Assert.Equal(0, typical.By(TimeSpan.Zero));
    }

    private static long Number(JsonElement element, string name) => element.GetProperty(name).GetInt64();

    private Task<long> CountAsync(string from) => Sql.CountAsync(env.Database.Superuser, from);

    private async Task<Browser> SignedInAsync(string role)
    {
        env.Clock.Now = Now.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }
}
