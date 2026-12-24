using System.Net;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace TriageHub.Integration.Tests;

/// <summary>The board finds open arrivals by index (docs/nfr.md, N6) and still leaves out only the closed ones.</summary>
public sealed class OpenArrivalsTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    /// <summary>
    /// The query as it was before the index (every arrival of the site whose state does not say closed), in the board's order: zone,
    /// then arrival time. Arrivals of the same minute had no fixed order before; now the id decides.
    /// </summary>
    private const string Before = """
        select coalesce(string_agg(a.id || ' ' || coalesce(s.current_zone, '-') || ' ' || coalesce(s.stage, 'registered') || ' '
                 || coalesce(s.status, case when a.brought_dead_flag then 'awaiting_death_confirmation' else 'waiting' end), E'\n'
                 order by array_position(array['red', 'yellow', 'green', 'black'], s.current_zone) nulls first, a.arrived_at, a.id), '')
          from registration.arrival a left join triage.arrival_state s on s.arrival_id = a.id
         where a.site_id = '{0}' and (s.status is null or s.status <> 'closed')
        """;

    [Fact]
    public async Task The_board_shows_every_arrival_that_is_not_closed_before_and_after_its_first_triage()
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "tablet");
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("Nurse", SessionEnvironment.Site1)))).StatusCode);
        var now = new DateTimeOffset(2026, 11, 10, 10, 30, 0, TimeSpan.FromHours(5.5));
        await TriageHub.Synthetic.Outputs.LoadAsync(TriageHub.Synthetic.Parameters.Load(), "snapshot", 3, now, env.Database.System, poolSize: 2);
        // One of each kind: no state yet, and a state that a later statement makes.
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            with fresh as (select id from registration.arrival where site_id = '{SessionEnvironment.Site1}' order by id limit 2)
            delete from triage.arrival_state where arrival_id in (select id from fresh);
            """);
        // Arrivals of the same minute, in every zone: the order may not depend on how the database finds them.
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            update registration.arrival a set arrived_at = date_trunc('hour', a.arrived_at) from triage.arrival_state s
             where s.arrival_id = a.id and s.status <> 'closed' and a.site_id = '{SessionEnvironment.Site1}'
            """);
        Assert.NotEqual("0", await env.ScalarAsync($"select count(*) from (select 1 from registration.arrival a join triage.arrival_state s on s.arrival_id = a.id where s.status <> 'closed' and a.site_id = '{SessionEnvironment.Site1}' group by a.arrived_at, s.current_zone having count(*) > 1) t"));
        await SameAsync(browser);

        await Sql.ExecuteAsync(env.Database.Superuser, "insert into triage.arrival_state (arrival_id, site_id, status, stage, mlc_status, is_pregnant, has_drug_allergy) select arrival_id, site_id, 'waiting', 'registered', 'none', false, false from triage.arrival_without_state where site_id = '" + SessionEnvironment.Site1 + "' limit 1");
        await SameAsync(browser);

        Assert.Equal("0", await env.ScalarAsync("select count(*) from triage.arrival_without_state w join triage.arrival_state s using (arrival_id)"));
        Assert.Equal("0", await env.ScalarAsync("select count(*) from registration.arrival a where not exists (select 1 from triage.arrival_state s where s.arrival_id = a.id) and not exists (select 1 from triage.arrival_without_state w where w.arrival_id = a.id)"));
    }

    private async Task SameAsync(Browser browser)
    {
        var board = await Browser.JsonAsync(await browser.GetAsync("/api/v1/board"));
        var shown = string.Join('\n', board.GetProperty("items").EnumerateArray().Select(i =>
            $"{i.GetProperty("arrivalId").GetGuid()} {i.GetProperty("zone").GetString() ?? "-"} {i.GetProperty("stage").GetString()} {i.GetProperty("status").GetString()}"));
        Assert.NotEqual("", shown);
        Assert.Equal(await env.ScalarAsync(string.Format(null, Before, SessionEnvironment.Site1)), shown);
    }
}

/// <summary>The patients who are waiting while the new version is deployed: the migration must carry each of them over.</summary>
public sealed class OpenArrivalsMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task The_migration_carries_over_every_arrival_that_has_no_state()
    {
        var database = await postgres.CreateDatabaseAsync("openarrivals", migrateAndSeed: true);
        // The generator writes today's columns, so the data goes in before the step back.
        var now = new DateTimeOffset(2026, 11, 10, 10, 30, 0, TimeSpan.FromHours(5.5));
        await TriageHub.Synthetic.Outputs.LoadAsync(TriageHub.Synthetic.Parameters.Load(), "snapshot", 3, now, database.System, poolSize: 2);
        var triage = Migrations.Modules().Single(m => m.ContextType.Name == "TriageDbContext");
        await using (var context = triage.CreateForMigrations(database.Owner))
        {
            await context.GetService<IMigrator>().MigrateAsync("20261224010128_TriageDevice", TestContext.Current.CancellationToken);
        }

        await Sql.ExecuteAsync(database.Superuser, "delete from triage.arrival_state where arrival_id in (select distinct on (site_id) arrival_id from triage.arrival_state where status <> 'closed' order by site_id, arrival_id)");
        const string Waiting = "select string_agg(a.id || ' ' || a.site_id, ',' order by a.id) from registration.arrival a where not exists (select 1 from triage.arrival_state s where s.arrival_id = a.id)";
        var before = await Sql.ScalarAsync<string>(database.Superuser, Waiting);
        Assert.False(string.IsNullOrEmpty(before));

        await Migrations.UpAsync(database.Owner);

        Assert.Equal(before, await Sql.ScalarAsync<string>(database.Superuser, "select string_agg(arrival_id || ' ' || site_id, ',' order by arrival_id) from triage.arrival_without_state"));
    }
}
