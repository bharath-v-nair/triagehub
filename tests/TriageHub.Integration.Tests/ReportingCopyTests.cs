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
    public async Task A_refresh_leaves_fresh_statistics_for_the_planner()
    {
        var browser = await SignedInAsync("Analyst", null);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync(Refresh)).StatusCode);
        Assert.Equal("t", await env.Session.ScalarAsync("""
            select case when c.reltuples = (select count(*) from analytics.research_visit) then 't' else 'reltuples ' || c.reltuples end
              from pg_class c where c.oid = 'analytics.research_visit'::regclass
            """));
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
              join registration.patient pt on pt.id = a.patient_id
              join research.pseudonym who on who.source_id = a.patient_id
              left join trial.site_mode_period m on m.site_id = a.site_id and a.token_day between m.planned_starts_on and m.planned_ends_on
             where (v.site_id, v.arrived_at) is distinct from (a.site_id, a.arrived_at)
                or (v.zone, v.suggested_zone, v.triaged_at) is distinct from (t.confirmed_zone, t.suggested_zone, t.clinical_at)
                or v.person_id <> who.research_id or extract(isodow from v.week_start) <> 1 or v.day - v.week_start not between 0 and 6
                or (v.period_index, v.site_mode) is distinct from (m.period_index, m.planned_mode)
                or coalesce(extract(year from age(a.token_day, pt.birth_date))::int, pt.age_estimate_years)
                     not between split_part(replace(v.age_band, '90+', '90-200'), '-', 1)::int and split_part(replace(v.age_band, '90+', '90-200'), '-', 2)::int
                or v.spo2 is distinct from (t.inputs ->> 'spo2')::numeric or v.temperature_c is distinct from (t.inputs ->> 'temperatureC')::numeric
            """));
        Assert.Equal("0", await env.Session.ScalarAsync("select count(*) from analytics.research_visit where age_band !~ '^([0-9]+-[0-9]+|90\\+)$'"));
    }

    [Fact]
    public async Task Only_a_lowering_without_a_reason_is_a_missing_reason()
    {
        await RefreshAsync();
        Assert.Equal(
            await env.Session.ScalarAsync("select count(*) from triage.triage where seq = 1 and 'override_reason_missing' = any (validation_flags)"),
            await env.Session.ScalarAsync("select count(*) from analytics.research_visit where override_reason_missing"));
        Assert.NotEqual("0", await env.Session.ScalarAsync("select count(*) from analytics.research_visit where override_reason_missing"));
        Assert.Equal("0", await env.Session.ScalarAsync(
            "select count(*) from analytics.research_visit where override_reason_missing and suggested_zone = 'green'"));
    }

    [Fact]
    public async Task An_offline_first_triage_received_after_a_re_triage_is_still_the_first_and_overlapping_periods_give_one_row()
    {
        await RefreshAsync();
        var visit = await env.Session.ScalarAsync("""
            select v.research_id from analytics.research_visit v join research.pseudonym p on p.research_id = v.research_id
              join triage.triage t on t.arrival_id = p.source_id where v.triage_count = 1 and v.period_index is not null order by v.research_id limit 1
            """);
        await using var connection = new NpgsqlConnection(env.Session.Database.Superuser);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using (var command = new NpgsqlCommand($"""
            create temp table late as select t.* from triage.triage t join research.pseudonym p on p.source_id = t.arrival_id where p.research_id = '{visit}';
            update late set id = gen_random_uuid(), seq = 2, clinical_at = clinical_at - interval '1 minute', inputs = inputs || jsonb_build_object('spo2', 'not a number');
            alter table late drop column vitals_complete;
            """, connection))
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var columns = await env.Session.ScalarAsync("""
            select string_agg(quote_ident(column_name), ', ') from information_schema.columns
             where table_schema = 'triage' and table_name = 'triage' and is_generated = 'NEVER' and is_identity = 'NO'
            """);
        await using (var command = new NpgsqlCommand($"""
            insert into triage.triage ({columns}) select {columns} from late;
            insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic)
            select v.site_id, 99, 'training', v.day, v.day, true from analytics.research_visit v where v.research_id = '{visit}';
            """, connection))
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            await RefreshAsync();
            Assert.Equal("2|99|t|t", await env.Session.ScalarAsync($"""
                select concat_ws('|', v.triage_count, v.period_index, v.spo2 is null,
                         v.triaged_at = (select min(t.clinical_at) from triage.triage t join research.pseudonym p on p.source_id = t.arrival_id where p.research_id = v.research_id))
                  from analytics.research_visit v where v.research_id = '{visit}'
                """));
        }
        finally
        {
            await using var undo = new NpgsqlCommand("delete from triage.triage t using late where t.id = late.id; delete from trial.site_mode_period where period_index = 99", connection);
            await undo.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_re_triage_counts_when_it_came_due_before_the_patient_left_and_an_unknown_due_time_counts_as_unknown()
    {
        await RefreshAsync();
        // A closed visit with one triage. Three earlier triages go in before it: the first is followed in time, the next two are not.
        var visit = await env.Session.ScalarAsync("""
            select v.research_id from analytics.research_visit v join research.pseudonym p on p.research_id = v.research_id
              join triage.triage t on t.arrival_id = p.source_id join triage.ed_exit e on e.arrival_id = p.source_id
             where v.triage_count = 1 and e.at > t.clinical_at order by v.research_id limit 1
            """);
        async Task<int[]> CountsAsync() => [.. (await env.Session.ScalarAsync(
            $"select concat_ws('|', coalesce(retriage_due, -1), coalesce(retriage_on_time, -1)) from analytics.research_visit where research_id = '{visit}'"))
            .Split('|').Select(int.Parse)];
        var before = await CountsAsync();
        var columns = await env.Session.ScalarAsync("""
            select string_agg(quote_ident(column_name), ', ') from information_schema.columns
             where table_schema = 'triage' and table_name = 'triage' and is_generated = 'NEVER' and is_identity = 'NO'
            """);
        async Task AddAsync(int seq, int minutesBefore, string due) => await Sql.ExecuteAsync(env.Session.Database.Superuser, $"""
            create temp table extra as select t.* from triage.triage t join research.pseudonym p on p.source_id = t.arrival_id where p.research_id = '{visit}' and t.seq = 1;
            update extra set id = gen_random_uuid(), seq = {seq}, clinical_at = clinical_at - interval '{minutesBefore} minutes', remark = 'due-time test',
                   retriage_due_at = clinical_at - interval '{minutesBefore} minutes' + {due};
            insert into triage.triage ({columns}) select {columns} from extra;
            drop table extra;
            """);
        try
        {
            await AddAsync(2, 100, "interval '15 minutes'");
            await AddAsync(3, 90, "interval '15 minutes'");
            await AddAsync(4, 60, "interval '15 minutes'");
            await RefreshAsync();
            Assert.Equal(new[] { before[0] + 3, before[1] + 1 }, await CountsAsync());

            await AddAsync(5, 30, "null::interval");
            await RefreshAsync();
            Assert.Equal(new[] { -1, -1 }, await CountsAsync());
        }
        finally
        {
            await Sql.ExecuteAsync(env.Session.Database.Superuser, "delete from triage.triage where remark = 'due-time test'");
        }
    }

    [Fact]
    public async Task Refreshes_asked_for_at_the_same_time_all_succeed_and_leave_one_row_per_arrival()
    {
        var browser = await SignedInAsync("Analyst", null);
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => browser.PostAsync(Refresh)));
        Assert.All(answers, a => Assert.True(a.IsSuccessStatusCode));
        Assert.Equal(await env.Session.ScalarAsync("select count(*) from registration.arrival where not is_training"),
            await env.Session.ScalarAsync("select count(*) from analytics.research_visit"));
    }

    [Theory]
    [InlineData("Analyst", "/api/v1/board")]
    [InlineData("Biostatistician", "/api/v1/board")]
    public async Task A_researcher_cannot_open_a_patient_screen(string role, string path)
    {
        var browser = await SignedInAsync(role, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync("/api/v1/patients/search", new { q = "Anu" })).StatusCode);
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
