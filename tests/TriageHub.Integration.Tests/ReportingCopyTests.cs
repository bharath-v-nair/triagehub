using System.Net;
using Npgsql;
using TriageHub.Modules.Research.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The reporting copy of ADR 0033 on its own database with generated arrivals at all seven sites: complete, de-identified,
/// stable across refreshes, and open only to the data analyst and the biostatistician.
/// </summary>
public sealed class ReportingCopyTests(ReportingCopyTests.Environment env) : IClassFixture<ReportingCopyTests.Environment>
{
    private const string Copy = "/api/v1/research/copy";
    private const string Refresh = "/api/v1/research/copy/refresh";

    /// <summary>One database for the class, with the demo profile's arrivals loaded once.</summary>
    public sealed class Environment(PostgresFixture postgres) : IAsyncLifetime
    {
        internal SessionEnvironment Session { get; } = new(postgres);

        public async ValueTask InitializeAsync()
        {
            await Session.InitializeAsync();
            await Outputs.LoadAsync(Parameters.Load(), "demo", 7, Session.Clock.GetUtcNow(), Session.Database.System, poolSize: 2);
        }

        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    [Theory]
    [InlineData("Analyst")]
    [InlineData("Biostatistician")]
    public async Task A_researcher_refreshes_the_copy_and_sees_every_arrival_of_all_seven_sites(string role)
    {
        var browser = await SignedInAsync(role, null);

        var response = await browser.PostAsync(Refresh);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Browser.JsonAsync(await browser.GetAsync(Copy));
        var arrivals = long.Parse(await env.Session.ScalarAsync("select count(*) from registration.arrival where not is_training"));
        Assert.Equal(arrivals, body.GetProperty("rows").GetInt64());
        Assert.Equal(7, body.GetProperty("sites").GetArrayLength());
        Assert.Equal(arrivals, body.GetProperty("sites").EnumerateArray().Sum(s => s.GetProperty("rows").GetInt64()));
        Assert.Equal("manual", body.GetProperty("reason").GetString());
        Assert.NotEqual("0", await env.Session.ScalarAsync("select count(*) from audit.audit_log where action = 'research.refresh' and actor_id is not null"));
    }

    [Theory]
    [InlineData("Coordinator", false)]
    [InlineData("PI", false)]
    [InlineData("Admin", false)]
    [InlineData("Doctor", true)]
    [InlineData("Nurse", true)]
    [InlineData("HospitalManager", true)]
    public async Task Other_roles_get_403(string role, bool atSite)
    {
        var browser = await SignedInAsync(role, atSite ? SessionEnvironment.Site1 : null);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Copy)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Refresh)).StatusCode);
    }

    [Fact]
    public async Task The_copy_holds_no_identifying_value_and_no_clinical_id()
    {
        await RefreshAsync();
        var columns = await env.Session.ScalarAsync(
            "select string_agg(column_name, ' ') from information_schema.columns where table_schema = 'analytics' and table_name = 'research_visit'");
        foreach (var word in new[] { "name", "phone ", "address", "uhid", "birth", "token", "staff", "nurse", "doctor_id", "note", "remark" })
        {
            Assert.DoesNotContain(word, columns + " ", StringComparison.Ordinal);
        }

        // No whole row, as text, holds any source id, name, phone or UHID.
        Assert.Equal("0", await env.Session.ScalarAsync("""
            select count(*) from (select string_agg(v::text, ' ') as text from analytics.research_visit v) copy
              join registration.patient p on position(p.id::text in copy.text) > 0 or position(p.name in copy.text) > 0
                or position(p.uhid in copy.text) > 0 or position(p.phone in copy.text) > 0
            """));
        Assert.Equal("0", await env.Session.ScalarAsync("select count(*) from analytics.research_visit v join registration.arrival a on a.id in (v.research_id, v.person_id)"));
    }

    [Fact]
    public async Task A_record_keeps_its_pseudonym_and_its_values_match_the_source()
    {
        await RefreshAsync();
        const string Digest = "select md5(string_agg(v::text, '|' order by v.research_id)) from analytics.research_visit v";
        var first = await env.Session.ScalarAsync(Digest);
        await RefreshAsync();
        Assert.Equal(first, await env.Session.ScalarAsync(Digest));

        Assert.Equal("0", await env.Session.ScalarAsync("""
            select count(*) from research.pseudonym p
              join analytics.research_visit v on v.research_id = p.research_id
              join registration.arrival a on a.id = p.source_id
              left join triage.triage t on t.arrival_id = a.id and t.seq = 1
             where (v.site_id, v.arrived_at) is distinct from (a.site_id, a.arrived_at)
                or (v.zone, v.suggested_zone, v.triaged_at) is distinct from (t.confirmed_zone, t.suggested_zone, t.clinical_at)
                or v.spo2 is distinct from (t.inputs ->> 'spo2')::numeric or v.temperature_c is distinct from (t.inputs ->> 'temperatureC')::numeric
            """));
        Assert.Equal("0", await env.Session.ScalarAsync("select count(*) from analytics.research_visit where age_band !~ '^([0-9]+-[0-9]+|90\\+)$'"));
    }

    [Fact]
    public async Task The_read_only_role_reads_the_copy_for_all_sites_and_nothing_behind_it()
    {
        await RefreshAsync();
        Assert.True(await AnalystCountAsync("all", "analytics.research_visit") > 0);
        // Under the all-sites scope the clinical tables and the live view stay closed; the pseudonym table always is.
        Assert.Equal(0, await AnalystCountAsync("all", "analytics.visit"));
        Assert.Equal(0, await AnalystCountAsync("site", "analytics.research_visit"));
        Assert.Equal(0, await AnalystCountAsync("", "analytics.research_visit"));
        foreach (var table in new[] { "research.pseudonym", "registration.patient where name is null", "research.refresh_run" })
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => AnalystCountAsync("all", table));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }

        await using var app = NpgsqlDataSource.Create(env.Session.Database.App);
        await using var command = app.CreateCommand("select count(*) from analytics.research_visit");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Theory]
    [InlineData(null, "2026-12-24T10:00:00+05:30", true)]
    [InlineData("2026-12-24T02:01:00+05:30", "2026-12-24T10:00:00+05:30", false)]
    [InlineData("2026-12-23T14:00:00+05:30", "2026-12-24T01:59:00+05:30", false)]
    [InlineData("2026-12-23T14:00:00+05:30", "2026-12-24T02:00:00+05:30", true)]
    [InlineData("2026-12-20T02:01:00+05:30", "2026-12-24T01:00:00+05:30", true)]
    public void A_nightly_refresh_is_due_once_after_two_in_the_morning(string? last, string now, bool due) =>
        Assert.Equal(due, NightlyRefresh.IsDue(last is null ? null : DateTimeOffset.Parse(last), DateTimeOffset.Parse(now)));

    private async Task RefreshAsync()
    {
        var response = await (await SignedInAsync("Analyst", null)).PostAsync(Refresh);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<Browser> SignedInAsync(string role, Guid? site)
    {
        var staff = await env.Session.NewStaffAsync(role, site, site is null ? SessionEnvironment.TotpSecret : null);
        var (browser, _) = await env.Session.DeviceBrowserAsync(site ?? SessionEnvironment.Site1, "laptop");
        var signIn = await browser.SignInAsync(SessionEnvironment.UserName(staff),
            totp: site is null ? SessionEnvironment.TotpAt(env.Session.Clock.GetUtcNow()) : null);
        Assert.True(signIn.IsSuccessStatusCode, await signIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return browser;
    }

    private async Task<long> AnalystCountAsync(string scope, string from)
    {
        await using var connection = new NpgsqlConnection(env.Session.Database.Analyst);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand($"select set_config('app.scope', '{scope}', true); select count(*) from {from}", connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        await reader.NextResultAsync(TestContext.Current.CancellationToken);
        await reader.ReadAsync(TestContext.Current.CancellationToken);
        return reader.GetInt64(0);
    }
}
