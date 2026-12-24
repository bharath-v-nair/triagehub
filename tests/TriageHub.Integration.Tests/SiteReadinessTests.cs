using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>
/// S17 site readiness (ADR 0043): four facts computed at each reading, open while anything is missing, and a "ready" in a
/// person's name that needs a note while a fact is open. Each test uses its own hospital.
/// </summary>
public sealed class SiteReadinessTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Path = "/api/v1/trial/readiness";

    private DateTimeOffset Now => env.Clock.GetUtcNow();

    /// <summary>A hospital with no staff and no devices, so the test owns every fact.</summary>
    private async Task<Guid> NewSiteAsync()
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into trial.site (id, code, name, is_lead, timezone) values ('{id}', 'T{id.ToString("N")[^8..]}', 'Test hospital', false, 'Asia/Kolkata')
            """);
        return id;
    }

    private async Task<JsonElement> SiteAsync(Browser reader, Guid site) =>
        (await Browser.JsonAsync(await reader.GetAsync(Path))).GetProperty("sites").EnumerateArray().Single(s => s.GetProperty("siteId").GetGuid() == site).Clone();

    private static string[] Open(JsonElement site) =>
        [.. site.GetProperty("facts").EnumerateArray().Where(f => !f.GetProperty("ok").GetBoolean()).Select(f => f.GetProperty("kind").GetString()!)];

    private static string Detail(JsonElement site, string kind) => string.Join(" | ", site.GetProperty("facts").EnumerateArray()
        .Single(f => f.GetProperty("kind").GetString() == kind).GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("detail").GetString()));

    private async Task<Guid> SeenDeviceAsync(Guid site, string kind, TimeSpan? ago = null)
    {
        var (id, _) = await env.NewDeviceAsync(site, kind);
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set last_seen_at = '{Now - (ago ?? TimeSpan.FromHours(1)):O}' where id = '{id}'");
        return id;
    }

    private Task CheckedAsync(Guid site, Guid device, TimeSpan ago, int failed = 0, int p95 = 120) => Sql.ExecuteAsync(env.Database.Superuser, $"""
        insert into trial.network_check (id, site_id, device_id, staff_id, at, sent, failed, p95_ms, passed)
        values ('{Guid.CreateVersion7()}', '{site}', '{device}', '{Guid.CreateVersion7()}', '{Now - ago:O}', 20, {failed}, {p95}, {failed == 0 && p95 <= 500})
        """);

    private Task PassedAsync(Guid site, Guid staff, params string[] cases) => Sql.ExecuteAsync(env.Database.Superuser, string.Join(';', cases.Select(c => $"""
        insert into trial.practice_attempt (id, site_id, staff_id, case_id, at, rule_version_id, expected_zone, chosen_zone, wrong_fields, passed)
        values ('{Guid.CreateVersion7()}', '{site}', '{staff}', '{c}', '{Now:O}', '{TriageTests.RuleV1}', 'red', 'red', array[]::text[], true)
        """)));

    private static readonly string[] AllCases = ["fever-adult", "chest-pain", "abdominal-pain", "child-fast-breathing", "pregnant-high-bp", "minor-head-injury"];

    private async Task<(Guid Site, Guid Nurse, Guid Tablet)> ReadySiteAsync()
    {
        var site = await NewSiteAsync();
        await env.NewStaffAsync("DEO", site);
        await env.NewStaffAsync("HospitalManager", site);
        var nurse = await env.NewStaffAsync("Nurse", site);
        var doctor = await env.NewStaffAsync("Doctor", site);
        await PassedAsync(site, nurse, AllCases);
        await PassedAsync(site, doctor, AllCases);
        await SeenDeviceAsync(site, "display");
        var tablet = Guid.Empty;
        foreach (var kind in new[] { "desk", "workstation", "tablet" })
        {
            tablet = await SeenDeviceAsync(site, kind);
            await CheckedAsync(site, tablet, TimeSpan.FromDays(1));
        }

        return (site, nurse, tablet);
    }

    private static Task<HttpResponseMessage> DecideAsync(Browser who, Guid site, object body) => who.SendAsync(HttpMethod.Post, $"{Path}/{site}", body, activity: true);

    [Fact]
    public async Task A_hospital_with_nothing_is_open_on_all_four_facts()
    {
        var site = await SiteAsync(await env.CentralAsync("FieldCoordinator"), await NewSiteAsync());
        Assert.Equal(["people", "devices", "training", "network"], Open(site));
        Assert.Equal(JsonValueKind.Null, site.GetProperty("decision").ValueKind);
    }

    [Fact]
    public async Task A_hospital_with_everything_has_no_open_fact()
    {
        var (site, _, _) = await ReadySiteAsync();
        Assert.Empty(Open(await SiteAsync(await env.CentralAsync("Coordinator"), site)));
    }

    [Fact]
    public async Task One_untrained_nurse_opens_training_and_somebody_who_left_does_not_count()
    {
        var (site, _, _) = await ReadySiteAsync();
        var reader = await env.CentralAsync("FieldCoordinator");
        var newcomer = await env.NewStaffAsync("Nurse", site);
        await PassedAsync(site, newcomer, "chest-pain", "chest-pain"); // the same patient twice is one

        var before = await SiteAsync(reader, site);
        Assert.Equal(["training"], Open(before));
        Assert.Contains("1 of 6 practice patients passed", Detail(before, "training"));

        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff set is_active = false where id = '{newcomer}'");
        Assert.Empty(Open(await SiteAsync(reader, site)));
    }

    [Theory]
    [InlineData(1, 0, 900, "too slow")]
    [InlineData(1, 2, 120, "2 of 20 requests lost")]
    [InlineData(8 * 24, 0, 120, "older than 7 days")]
    public async Task Only_the_newest_good_and_recent_connection_check_counts(int hoursAgo, int failed, int p95, string says)
    {
        var (site, _, _) = await ReadySiteAsync();
        var tablet = await SeenDeviceAsync(site, "tablet");
        await CheckedAsync(site, tablet, TimeSpan.FromDays(9)); // a good one, but an older one
        await CheckedAsync(site, tablet, TimeSpan.FromHours(hoursAgo), failed, p95);

        var body = await SiteAsync(await env.CentralAsync("PI"), site);

        Assert.Equal(["network"], Open(body));
        Assert.Contains(says, Detail(body, "network"));
    }

    [Fact]
    public async Task A_device_that_was_not_seen_today_opens_devices()
    {
        var (site, _, tablet) = await ReadySiteAsync();
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.device set last_seen_at = '{Now - TimeSpan.FromHours(25):O}' where id = '{tablet}'");
        Assert.Equal(["devices"], Open(await SiteAsync(await env.CentralAsync("PI"), site)));
    }

    [Fact]
    public async Task Ready_with_an_open_fact_needs_a_note_and_keeps_what_was_open()
    {
        var site = await NewSiteAsync();
        var who = await env.CentralAsync("FieldCoordinator");

        var refused = await DecideAsync(who, site, new { ready = true });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("facts_open", await Browser.CodeAsync(refused));

        Assert.Equal(HttpStatusCode.NoContent, (await DecideAsync(who, site, new { ready = true, note = "Devices arrive on Monday" })).StatusCode);
        var decision = (await SiteAsync(who, site)).GetProperty("decision");
        Assert.True(decision.GetProperty("ready").GetBoolean());
        Assert.Equal(4, decision.GetProperty("openFacts").GetArrayLength());
        Assert.Equal("Test FieldCoordinator", decision.GetProperty("by").GetString());

        env.Clock.Now += TimeSpan.FromMinutes(1); // the later record counts
        Assert.Equal(HttpStatusCode.NoContent, (await DecideAsync(who, site, new { ready = false })).StatusCode);
        Assert.False((await SiteAsync(who, site)).GetProperty("decision").GetProperty("ready").GetBoolean());
        Assert.Equal("2", await env.ScalarAsync($"select count(*) from trial.readiness_decision where site_id = '{site}'"));
        Assert.Equal("0", await env.ScalarAsync("select count(*) from audit.audit_log a where a::text like '%arrive on Monday%'"));
    }

    [Fact]
    public async Task Only_the_study_team_reads_it_and_only_two_roles_record()
    {
        var site = await NewSiteAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await (await env.CentralAsync("Analyst")).GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await LiveUpdateTests.StaffAsync(env, "Nurse", SessionEnvironment.Site1)).GetAsync(Path)).StatusCode);
        var pi = await env.CentralAsync("PI");
        Assert.False((await Browser.JsonAsync(await pi.GetAsync(Path))).GetProperty("canDecide").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await DecideAsync(pi, site, new { ready = false })).StatusCode);
        var coordinator = await env.CentralAsync("Coordinator");
        Assert.Equal(HttpStatusCode.NotFound, (await DecideAsync(coordinator, Guid.CreateVersion7(), new { ready = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await DecideAsync(coordinator, site, new { note = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_record_is_never_edited_or_removed()
    {
        await DecideAsync(await env.CentralAsync("Coordinator"), await NewSiteAsync(), new { ready = false });
        foreach (var sql in new[] { "update trial.readiness_decision set ready = true", "delete from trial.readiness_decision" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<object>(env.Database.System, sql, ("app.scope", "system")));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }
}
