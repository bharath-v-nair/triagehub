using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.Modules.Reporting.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>S13 safety review (ADR 0041): each sign found once, for the two central roles only, and closed by a person with a finding.</summary>
public sealed class SafetyReviewTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public async Task Each_sign_is_found_once_and_matches_the_rows()
    {
        await LoadAsync();
        Assert.Equal(0, await FindAsync());

        var kinds = await env.ScalarAsync("select string_agg(distinct sign, ',' order by sign) from reporting.safety_case");
        Assert.Contains("green_then_icu", kinds, StringComparison.Ordinal);
        Assert.Contains("late_doctor", kinds, StringComparison.Ordinal);
        Assert.Contains("no_reason", kinds, StringComparison.Ordinal);
        Assert.Equal(await CountAsync("triage.triage t join registration.arrival a on a.id = t.arrival_id where t.suggested_zone = 'red' and t.confirmed_zone <> 'red' and not a.is_training"
            + " and a.arrived_at >= '2026-08-18T14:00+05:30' and not exists (select 1 from triage.disposition d where d.arrival_id = a.id and d.kind = 'brought_dead')"),
            await CountAsync("reporting.safety_case where kind = 'red_lowered'"));
        // Every delay is past twice the target or an unseen patient, and is measured against Red or Yellow.
        Assert.Equal(0L, await CountAsync("reporting.safety_case where kind = 'long_delay' and sign = 'late_doctor' and (facts ->> 'minutes')::int <= 2 * (facts ->> 'target')::int"));
        Assert.Equal(0L, await CountAsync("reporting.safety_case where kind = 'long_delay' and facts ->> 'target' not in ('10', '30')"));
        // No name, note or staff id in the facts.
        string[] allowed = ["day", "device", "given", "held", "minutes", "outcome", "reason", "role", "rules", "seen", "target", "token"];
        var keys = await env.ScalarAsync("select string_agg(distinct k, ',') from reporting.safety_case, jsonb_object_keys(facts) k where sign <> 'reported'");
        Assert.Empty(keys!.Split(',').Except(allowed));
    }

    [Fact]
    public async Task A_late_sign_is_added_and_the_old_cases_stay()
    {
        await LoadAsync();
        var before = await CountAsync("reporting.safety_case");
        // A Green patient whose offline tablet delivers a Red re-triage, and the server's rules see Red where the device saw Green.
        var arrival = await env.ScalarAsync($"""
            select a.id from registration.arrival a join triage.triage t on t.arrival_id = a.id
             where a.site_id = '{SessionEnvironment.Site1}' and a.arrived_at > '2026-11-01' and t.confirmed_zone = 'green' and t.suggested_zone = 'green'
               and not exists (select 1 from reporting.safety_case c where c.arrival_id = a.id)
               and not exists (select 1 from triage.disposition d where d.arrival_id = a.id and d.kind = 'brought_dead')
               and (select count(*) from triage.triage n where n.arrival_id = a.id) = 1 limit 1
            """);
        var columns = await env.ScalarAsync("""
            select string_agg(quote_ident(column_name), ', ') from information_schema.columns
             where table_schema = 'triage' and table_name = 'triage' and is_generated = 'NEVER' and is_identity = 'NO'
            """);
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            create temp table later as select * from triage.triage where arrival_id = '{arrival}';
            update later set id = gen_random_uuid(), seq = 2, clinical_at = clinical_at + interval '40 minutes', confirmed_zone = 'red', suggested_zone = 'red', server_zone = 'red';
            insert into triage.triage ({columns}) select {columns} from later;
            update later set id = gen_random_uuid(), seq = 3, clinical_at = clinical_at + interval '10 minutes', confirmed_zone = 'green', suggested_zone = 'green', server_zone = 'red';
            insert into triage.triage ({columns}) select {columns} from later;
            """);
        Assert.Equal(2, await FindAsync());
        Assert.Equal(before + 2, await CountAsync("reporting.safety_case"));
        Assert.Equal("green_then_red,rules_disagree", await env.ScalarAsync($"select string_agg(sign, ',' order by sign) from reporting.safety_case where arrival_id = '{arrival}'"));
        Assert.Equal("40", await env.ScalarAsync($"select facts ->> 'minutes' from reporting.safety_case where arrival_id = '{arrival}' and sign = 'green_then_red'"));
    }

    [Fact]
    public async Task Two_reviewers_take_up_close_and_open_a_case_without_crossing()
    {
        await LoadAsync();
        var architect = await env.CentralAsync("ClinicalArchitect");
        var pi = await env.CentralAsync("PI");
        var list = await Browser.JsonAsync(await architect.GetAsync("/api/v1/safety/cases?kind=long_delay&site=S01"));
        var id = list.GetProperty("cases")[0].GetProperty("id").GetString();
        Assert.All(list.GetProperty("cases").EnumerateArray(), c => Assert.Equal(("long_delay", "S01", "open"),
            (c.GetProperty("kind").GetString(), c.GetProperty("siteCode").GetString(), c.GetProperty("status").GetString())));

        Assert.Equal(HttpStatusCode.NoContent, await NoteAsync(architect, id, new { kind = "reviewing", after = (long?)null }));
        // The PI still has the page from before: nothing is written over the architect's step.
        Assert.Equal(HttpStatusCode.Conflict, await NoteAsync(pi, id, new { kind = "closed", finding = "process", text = "Ward was full", after = (long?)null }));
        var last = await LastAsync(pi, id);
        Assert.Equal(HttpStatusCode.BadRequest, await NoteAsync(pi, id, new { kind = "closed", text = "Ward was full", after = last }));
        Assert.Equal(HttpStatusCode.BadRequest, await NoteAsync(pi, id, new { kind = "comment", text = "  ", after = last }));
        Assert.Equal(HttpStatusCode.Conflict, await NoteAsync(pi, id, new { kind = "reopened", text = "Too early", after = last }));
        Assert.Equal(HttpStatusCode.NoContent, await NoteAsync(pi, id, new { kind = "closed", finding = "process", text = "Ward was full", after = last }));

        Assert.DoesNotContain(id!, await (await architect.GetAsync("/api/v1/safety/cases?kind=long_delay&site=S01")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains(id!, await (await architect.GetAsync("/api/v1/safety/cases?status=closed")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, await NoteAsync(architect, id, new { kind = "reopened", text = "The ward had beds", after = await LastAsync(architect, id) }));
        var one = await Browser.JsonAsync(await architect.GetAsync($"/api/v1/safety/cases/{id}"));
        Assert.Equal("open", one.GetProperty("case").GetProperty("status").GetString());
        Assert.Equal(["reviewing", "closed", "reopened"], one.GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("kind").GetString()));
        Assert.Equal(3L, await CountAsync($"audit.audit_log where entity = 'reporting.safety_case' and entity_id = '{id}' and action like 'safety.%'"));

        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.System, $"delete from reporting.safety_note where case_id = '{id}'"));
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, $"update reporting.safety_case set kind = 'incident' where id = '{id}'"));
    }

    [Fact]
    public async Task An_incident_is_saved_once_with_its_hazard()
    {
        await LoadAsync();
        var architect = await env.CentralAsync("ClinicalArchitect");
        var id = Guid.NewGuid();
        object Incident(string hazard = "H5", string day = "2026-11-09", string site = "S02", string text = "Nobody came for the re-triage") => new { id, siteCode = site, hazard, day, text };
        foreach (var wrong in new[] { Incident(hazard: "5"), Incident(day: "2026-11-11"), Incident(site: "S99"), Incident(text: " ") })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await architect.PostAsync("/api/v1/safety/cases", wrong)).StatusCode);
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await architect.PostAsync("/api/v1/safety/cases", Incident())).StatusCode);
        }

        var one = await Browser.JsonAsync(await architect.GetAsync($"/api/v1/safety/cases/{id}"));
        Assert.Equal("H5", one.GetProperty("case").GetProperty("facts").GetProperty("hazard").GetString());
        Assert.Equal("Nobody came for the re-triage", Assert.Single(one.GetProperty("notes").EnumerateArray()).GetProperty("text").GetString());
    }

    [Fact]
    public async Task The_trend_counts_the_cases_and_arrivals_of_each_week_and_site()
    {
        await LoadAsync();
        var body = await Browser.JsonAsync(await (await env.CentralAsync("PI")).GetAsync("/api/v1/safety/trend?kind=long_delay"));
        var weeks = body.GetProperty("weeks").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.Equal((12, "2026-08-24", "2026-11-09"), (weeks.Count, weeks[0], weeks[^1]));
        var site = body.GetProperty("sites")[0];
        const string Week = ">= '2026-11-02T00:00+05:30' and {0} < '2026-11-09T00:00+05:30'";
        Assert.Equal(await CountAsync($"registration.arrival where site_id = '{SessionEnvironment.Site1}' and arrived_at {string.Format(null, Week, "arrived_at")}"), site.GetProperty("arrivals")[10].GetInt64());
        Assert.Equal(await CountAsync($"reporting.safety_case where kind = 'long_delay' and site_id = '{SessionEnvironment.Site1}' and occurred_at {string.Format(null, Week, "occurred_at")}"), site.GetProperty("cases")[10].GetInt64());
    }

    [Fact]
    public async Task Nobody_else_can_open_it()
    {
        foreach (var role in new[] { "Coordinator", "Biostatistician", "Admin" })
        {
            var browser = await env.CentralAsync(role);
            foreach (var path in new[] { "trend", "cases", $"cases/{Guid.NewGuid()}" })
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"/api/v1/safety/{path}")).StatusCode);
            }
        }

        var (manager, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("HospitalManager", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await manager.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/v1/safety/cases")).StatusCode);
    }

    private static async Task<HttpStatusCode> NoteAsync(Browser browser, string? id, object note) => (await browser.PostAsync($"/api/v1/safety/cases/{id}/notes", note)).StatusCode;

    private static async Task<long?> LastAsync(Browser browser, string? id) =>
        (await Browser.JsonAsync(await browser.GetAsync($"/api/v1/safety/cases/{id}"))).GetProperty("notes").EnumerateArray().Last().GetProperty("id").GetInt64();

    private async Task LoadAsync()
    {
        env.Clock.Now = Now.ToUniversalTime();
        if (await CountAsync("registration.arrival") == 0)
        {
            await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Now, env.Database.System, poolSize: 2);
            Assert.True(await FindAsync() > 0);
        }
    }

    private Task<int?> FindAsync() => env.Api.Services.GetRequiredService<SafetyFinder>().FindAsync(TestContext.Current.CancellationToken);

    private Task<long> CountAsync(string from) => Sql.CountAsync(env.Database.Superuser, from);
}
