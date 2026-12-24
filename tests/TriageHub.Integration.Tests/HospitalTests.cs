using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Reporting.Internal;
using TriageHub.Modules.Triage.Contracts;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>S9 hospital dashboard (ADR 0039, <c>GET /hospital/today</c>): the manager's own hospital only, counts that match the rows.</summary>
public sealed class HospitalTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private const string Today = "a.arrived_at >= '2026-11-10T00:00+05:30' and a.arrived_at < '2026-11-11T00:00+05:30' and not a.is_training";

    // Loaded once, by whichever test needs it first.
    private readonly Lazy<Task> _loaded = new(() => LoadOnceAsync(env));

    [Fact]
    public async Task The_manager_sees_the_own_hospital_with_figures_that_match_the_rows()
    {
        env.Clock.Now = Now.ToUniversalTime();
        await _loaded.Value;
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
        var open = await CountAsync($"registration.arrival a left join triage.arrival_state s on s.arrival_id = a.id where a.site_id = '{SessionEnvironment.Site1}' and coalesce(s.status, '') <> 'closed'");
        var grouped = now.GetProperty("zones").EnumerateArray().Sum(z => Number(z, "here"));
        Assert.Equal(open, grouped + Number(now, "awaitingDeathConfirmation") + Number(now, "deceased") + Number(now, "openOver24h"));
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

    [Fact]
    public async Task A_late_offline_first_triage_and_the_zone_of_the_server_count_in_the_figures()
    {
        await _loaded.Value;
        // A seen Green patient of today whose device and server rules agreed, with one triage.
        var arrival = await env.ScalarAsync($"""
            select a.id from registration.arrival a join triage.triage t on t.arrival_id = a.id join triage.arrival_state s on s.arrival_id = a.id
             where a.site_id = '{SessionEnvironment.Site1}' and {Today} and t.confirmed_zone = 'green' and s.first_doctor_at is not null
               and (select count(*) from triage.triage n where n.arrival_id = a.id) = 1 limit 1
            """);
        var columns = await env.ScalarAsync("""
            select string_agg(quote_ident(column_name), ', ') from information_schema.columns
             where table_schema = 'triage' and table_name = 'triage' and is_generated = 'NEVER' and is_identity = 'NO'
            """);
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            create temp table late as select * from triage.triage where arrival_id = '{arrival}';
            update late set id = gen_random_uuid(), seq = 2, clinical_at = clinical_at - interval '1 minute', suggested_zone = 'green', server_zone = 'red';
            insert into triage.triage ({columns}) select {columns} from late;
            """);

        await using var scope = env.Api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(TestContext.Current.CancellationToken);
        var visits = await FiguresQuery.VisitsAsync(transaction, SessionEnvironment.Site1, Now.AddDays(-1), Now.AddDays(1), TestContext.Current.CancellationToken);
        var at = DateTimeOffset.Parse(await env.ScalarAsync($"select to_char(min(clinical_at) at time zone 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') from triage.triage where arrival_id = '{arrival}'"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(visits, v => v.TriagedAt == at && v.ServerZone == "red" && v.RulesZone == "green");
    }

    [Fact]
    public async Task The_rows_give_the_exact_visit_for_each_way_it_can_end()
    {
        await _loaded.Value;
        // Nine closed visits of another hospital, moved to a day of their own and then given a known course.
        var ids = (await env.ScalarAsync($"""
            select string_agg(id::text, ',') from (
              select a.id from registration.arrival a join triage.triage t on t.arrival_id = a.id join triage.disposition d on d.arrival_id = a.id
                join triage.ed_exit e on e.arrival_id = a.id join triage.arrival_state s on s.arrival_id = a.id
               where a.site_id = '{SessionEnvironment.Site2}' and a.arrived_at < '2026-10-01' and not a.is_training
               group by a.id having count(*) = 1 order by a.id limit 9) x
            """)).Split(',');
        Assert.Equal(9, ids.Length);
        string Is(params int[] which) => $"in ({string.Join(", ", which.Select(i => $"'{ids[i]}'"))})";
        var all = Is([.. Enumerable.Range(0, 9)]);
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            set session_replication_role = replica;
            update registration.arrival set arrived_at = '2027-01-05T10:00+05:30', brought_dead_flag = id {Is(3, 4)}, is_training = id {Is(5)} where id {all};
            update triage.triage set clinical_at = '2027-01-05T10:05+05:30', confirmed_zone = 'green', suggested_zone = 'green', server_zone = 'green', validation_flags = array[]::text[] where arrival_id {all};
            update triage.triage set suggested_zone = 'red', validation_flags = array['red_lowered_without_doctor'] where arrival_id {Is(6)};
            update triage.arrival_state set first_doctor_at = case when arrival_id {Is(0, 1, 3, 4)} then null else timestamptz '2027-01-05T10:20+05:30' end where arrival_id {all};
            update triage.disposition set at = '2027-01-05T11:00+05:30', kind = case when arrival_id {Is(1, 2)} then 'absconded' else 'discharged' end where arrival_id {all};
            delete from triage.disposition where arrival_id {Is(0, 3)};
            update triage.ed_exit set at = '2027-01-05T11:30+05:30' where arrival_id {all};
            update triage.ed_exit set kind = 'lwbs' where arrival_id {Is(0)};
            delete from triage.ed_exit where arrival_id {Is(1, 2, 3)};
            delete from triage.triage where arrival_id {Is(3, 8)};
            reset session_replication_role;
            """);
        await using var scope = env.Api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginSystemAsync(TestContext.Current.CancellationToken);
        DateTimeOffset at = new(2027, 1, 5, 4, 30, 0, TimeSpan.Zero), triaged = at.AddMinutes(5), doctor = at.AddMinutes(20), decided = at.AddMinutes(60), left = at.AddMinutes(90);
        var visits = await FiguresQuery.VisitsAsync(transaction, SessionEnvironment.Site2, at.AddHours(-10), at.AddHours(14), TestContext.Current.CancellationToken);

        Visit[] expected =
        [
            new(at, false, "green", "green", triaged, null, null, left, true, "green"), // closed as left without being seen
            new(at, false, "green", "green", triaged, null, "absconded", decided, true, "green"), // absconded before a doctor
            new(at, false, "green", "green", triaged, doctor, "absconded", decided, false, "green"), // absconded after a doctor
            new(at, true, null, null, null, null, null, null, false), // the desk's brought-dead flag, nobody has looked yet
            new(at, false, "green", "green", triaged, null, "discharged", left, false, "green"), // the same flag, but a triage says otherwise
            new(at, false, "red", "red", triaged, doctor, "discharged", left, false, "green"), // a Red lowered without a doctor stays Red
            new(at, false, "green", "green", triaged, doctor, "discharged", left, false, "green"),
            new(at, false, null, null, null, doctor, "discharged", left, false), // a doctor before any triage
        ];
        Assert.Equal(expected.Select(v => v.ToString()).Order(StringComparer.Ordinal), visits.Select(v => (v with { DecidedAt = null }).ToString()).Order(StringComparer.Ordinal));
        Assert.Equal(new WaitFigure(6, 1, 0, 5), SiteFigures.From(visits, Now.AddYears(1)).Triage with { MedianMinutes = 5 });
    }

    [Fact]
    public void Everyone_here_is_in_one_group_as_on_the_board()
    {
        Dictionary<Guid, DateTimeOffset> arrived = [];
        OpenArrival Patient(double? minutes, string? zone, string[]? rules = null, string? decision = null, bool seen = false, string timer = "on_time", string status = "waiting")
        {
            var id = Guid.CreateVersion7();
            if (minutes is { } m)
            {
                arrived[id] = Now.AddMinutes(-m);
            }

            return new(id, zone, "triaged", status, null, timer, null, null, seen ? Now : null, Decision: decision is null ? null : new(decision, Now.AddMinutes(-50)), RulesZones: rules);
        }

        const double day = 25 * 60;
        var now = HospitalEndpoints.Now(
        [
            Patient(day, "red"), // a Red is never set aside
            Patient(day, "green", ["red"]), // nor one that the rules call Red
            Patient(day, "green"), // set aside: still here?
            Patient(15, "green", ["green", "red"]), // the server says Red: over the Red target
            Patient(45, "green", ["incomplete"]), // incomplete counts as Yellow: over 30 minutes
            Patient(45, "green"), // inside its target
            Patient(300, "yellow", decision: "admitted_ward", seen: true, timer: "overdue"), // a boarder whose re-triage is late
            Patient(200, "black", decision: "died_in_ed", seen: true, status: "decided"), // a body is not waiting for triage
            Patient(5, null, status: "awaiting_death_confirmation"),
            Patient(60, null, seen: true), // with a doctor before triage: not waiting
            Patient(12, null),
            Patient(null, "yellow"), // no arrival time: counts as late
        ], arrived, Now);

        Assert.Equal((9, 1, 1, 1), (now.Open, now.AwaitingDeathConfirmation, now.Deceased, now.OpenOver24h));
        Assert.Equal(new HospitalEndpoints.RedNow(3, 2, (int)day), now.Red);
        Assert.Equal((1, 1, 50), (now.RetriageOverdue, now.WaitingForBed, now.LongestBedWaitMinutes));
        Assert.Equal(
        [
            new("none", 2, 1, 1, 12, 10),
            new("red", 1, 1, 1, (int)day, 10),
            new("yellow", 2, 1, 1, null, 30),
            new("green", 4, 4, 3, (int)day, 120),
        ], now.Zones);
    }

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

    private static async Task LoadOnceAsync(SessionEnvironment env)
    {
        if (await Sql.CountAsync(env.Database.Superuser, "registration.arrival") == 0)
        {
            // As in the demo: a sample of the closed days for the shape of a typical day, and today with the full rollups.
            await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Now, env.Database.System, poolSize: 2);
            await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
        }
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
