using System.Net;

namespace TriageHub.Integration.Tests;

/// <summary>The board finds open arrivals by index (docs/nfr.md, N6) and still leaves out only the closed ones.</summary>
public sealed class OpenArrivalsTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    /// <summary>The rule as it was first written: every arrival of the site whose state does not say closed.</summary>
    private const string Rule = """
        select coalesce(string_agg(a.id::text, ',' order by a.id), '') from registration.arrival a left join triage.arrival_state s on s.arrival_id = a.id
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
            insert into triage.arrival_without_state select a.id, a.site_id from registration.arrival a
             where not exists (select 1 from triage.arrival_state s where s.arrival_id = a.id) on conflict do nothing;
            """);
        await SameAsync(browser);

        await Sql.ExecuteAsync(env.Database.Superuser, "insert into triage.arrival_state (arrival_id, site_id, status, stage, mlc_status, is_pregnant, has_drug_allergy) select arrival_id, site_id, 'waiting', 'registered', 'none', false, false from triage.arrival_without_state limit 1");
        await SameAsync(browser);

        Assert.Equal("0", await env.ScalarAsync("select count(*) from triage.arrival_without_state w join triage.arrival_state s using (arrival_id)"));
        Assert.Equal("0", await env.ScalarAsync("select count(*) from registration.arrival a where not exists (select 1 from triage.arrival_state s where s.arrival_id = a.id) and not exists (select 1 from triage.arrival_without_state w where w.arrival_id = a.id)"));
    }

    private async Task SameAsync(Browser browser)
    {
        var board = await Browser.JsonAsync(await browser.GetAsync("/api/v1/board"));
        var shown = string.Join(',', board.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("arrivalId").GetGuid().ToString()).Order(StringComparer.Ordinal));
        Assert.NotEqual("", shown);
        Assert.Equal(await env.ScalarAsync(string.Format(null, Rule, SessionEnvironment.Site1)), shown);
    }
}
