using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using TriageHub.Modules.Reporting.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>The audit search of S10 (ADR 0046): by days, hospital, person, role and kind of action; for two roles; in the log itself.</summary>
public sealed partial class AuditSearchTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    [Fact]
    public async Task An_admin_finds_what_one_person_did_and_the_search_is_in_the_log_without_the_typed_name()
    {
        var (_, name, arrival) = await RegistrarAsync(SessionEnvironment.Site1);
        var admin = await env.CentralAsync("Admin");
        var rows = await RowsAsync(admin, $"&person={name[..6].ToLowerInvariant()}");
        Assert.All(rows, r => Assert.Equal((name, "DEO", "S01", true), (Text(r, "person"), Text(r, "role"), Text(r, "site"), r.GetProperty("intact").GetBoolean())));
        var added = Assert.Single(rows, r => Text(r, "action") == "insert" && Text(r, "entity") == "registration.arrival");
        Assert.Equal(arrival, added.GetProperty("visit").GetProperty("arrivalId").GetGuid());
        Assert.Equal("Test laptop", Text(added, "device"));
        Assert.Contains(rows, r => Text(r, "action") == "session.sign_in" && r.GetProperty("visit").ValueKind == JsonValueKind.Null);

        // Nothing that was written, and no patient: only names of fields.
        var raw = await (await admin.GetAsync(Path($"&person={name}"))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var patient = await env.ScalarAsync($"select p.name from registration.patient p join registration.arrival a on a.patient_id = p.id where a.id = '{arrival}'");
        Assert.NotEmpty(patient);
        Assert.DoesNotContain(patient, raw, StringComparison.Ordinal);

        var logged = await env.ScalarAsync($"""
            select string_agg(after::text, ' ') from audit.audit_log
             where action = 'audit.search' and after -> 'people' @> (select to_jsonb(id::text) from identity.staff where display_name = '{name}')
            """);
        Assert.DoesNotContain(name, logged, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"people\": [\"", logged, StringComparison.Ordinal);
        Assert.Contains(await RowsAsync(admin, "&kind=searched"), r => Text(r, "action") == "audit.search");
        foreach (var kind in new[] { "changed", "searched", "signed_in" })
        {
            var some = await RowsAsync(admin, $"&kind={kind}");
            Assert.NotEmpty(some);
            Assert.All(some, r => Assert.Matches(AuditSearchEndpoints.Kinds[kind], Text(r, "action")!));
        }
    }

    [Fact]
    public async Task A_search_that_finds_nobody_is_logged_too_and_wildcards_are_letters()
    {
        var admin = await env.CentralAsync("Admin");
        var before = await Sql.CountAsync(env.Database.Superuser, "audit.audit_log where action = 'audit.search'");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Path("&person=nobody-has-this"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Path("&person=%25%25"))).StatusCode);
        Assert.Equal(before + 2, await Sql.CountAsync(env.Database.Superuser, "audit.audit_log where action = 'audit.search'"));
    }

    [Fact]
    public async Task A_hospitals_admin_finds_that_hospital_only()
    {
        var (_, here, _) = await RegistrarAsync(SessionEnvironment.Site1);
        var (_, there, _) = await RegistrarAsync(SessionEnvironment.Site2);
        var admin = await SignedInAsync("Admin", SessionEnvironment.Site1, "Test Admin");
        Assert.All(await RowsAsync(admin, ""), r => Assert.Equal("S01", Text(r, "site")));
        Assert.NotEmpty(await RowsAsync(admin, $"&person={here}&site=s01"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Path($"&person={there}"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(Path("&site=S02"))).StatusCode);
        Assert.NotEmpty(await RowsAsync(await env.CentralAsync("Admin"), $"&person={there}&site=S02"));
    }

    [Fact]
    public async Task The_architect_searches_by_role_and_sees_no_name_and_other_roles_get_nothing()
    {
        var (_, name, _) = await RegistrarAsync(SessionEnvironment.Site1);
        var architect = await env.CentralAsync("ClinicalArchitect");
        var rows = await RowsAsync(architect, "&role=DEO&kind=changed");
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(("DEO", null), (Text(r, "role"), Text(r, "person"))));
        Assert.Equal(HttpStatusCode.Forbidden, (await architect.GetAsync(Path($"&person={name}"))).StatusCode);
        foreach (var role in new[] { "PI", "Coordinator", "Analyst" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await (await env.CentralAsync(role)).GetAsync(Path(""))).StatusCode);
        }

        foreach (var role in new[] { "Doctor", "Nurse", "DEO", "HospitalManager" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await (await SignedInAsync(role, SessionEnvironment.Site1, "Test Other")).GetAsync(Path(""))).StatusCode);
        }
    }

    [Theory]
    [InlineData("from=2026-11-01")]
    [InlineData("from=2026-11-02&to=2026-11-01")]
    [InlineData("from=2026-11-01&to=2026-12-02")]
    [InlineData("from=2026-11-01&to=2026-11-01&kind=everything")]
    [InlineData("from=2026-11-01&to=2026-11-01&site=S99")]
    [InlineData("from=2026-11-01&to=2026-11-01&person=a")]
    [InlineData("from=2026-11-01&to=2026-11-01&role=Somebody")]
    [InlineData("from=9999-12-31&to=9999-12-31")]
    [InlineData("from=0001-01-01&to=0001-01-01")]
    public async Task A_search_without_limits_is_refused(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await (await env.CentralAsync("Admin")).GetAsync($"/api/v1/audit/search?{query}")).StatusCode);

    [Fact]
    public async Task Days_are_days_in_India_the_newest_comes_first_and_a_long_list_says_so()
    {
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            insert into audit.audit_log (id, at, role, site_id, action, entity)
            select gen_random_uuid(), t, 'Nurse', '{SessionEnvironment.Site1}', 'update', 'test.edge'
              from unnest(array['2027-01-09T23:59:59+05:30', '2027-01-10T00:00:00+05:30', '2027-01-10T23:59:59+05:30', '2027-01-11T00:00:00+05:30']::timestamptz[]) t;
            insert into audit.audit_log (id, at, role, site_id, action, entity)
            select gen_random_uuid(), '2027-01-20T10:00:00+05:30'::timestamptz + n * interval '0 seconds', 'Nurse', '{SessionEnvironment.Site1}', 'update', 'test.many' from generate_series(1, 201) n;
            """);
        var admin = await env.CentralAsync("Admin");
        var day = await RowsAsync(admin, "", "2027-01-10", "2027-01-10");
        Assert.Equal(["2027-01-10T18:29:59+00:00", "2027-01-09T18:30:00+00:00"], day.Select(r => r.GetProperty("at").GetDateTimeOffset().ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:sszzz", null)));

        var body = await Browser.JsonAsync(await admin.GetAsync(Path("", "2027-01-20", "2027-01-20")));
        Assert.True(body.GetProperty("more").GetBoolean());
        Assert.Equal(AuditSearchEndpoints.MaxRows, body.GetProperty("rows").GetArrayLength());

        // The next page is the one row that is left, also when the times are equal.
        var last = body.GetProperty("rows").EnumerateArray().Last();
        var next = $"&before={Uri.EscapeDataString(Text(last, "at")!)}&beforeId={Text(last, "id")}";
        var older = await Browser.JsonAsync(await admin.GetAsync(Path(next, "2027-01-20", "2027-01-20")));
        Assert.False(older.GetProperty("more").GetBoolean());
        Assert.DoesNotContain(Text(Assert.Single(older.GetProperty("rows").EnumerateArray()), "id"), body.GetProperty("rows").EnumerateArray().Select(r => Text(r, "id")));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(Path($"&beforeId={Text(last, "id")}"))).StatusCode);

        await Sql.ExecuteAsync(env.Database.Superuser, """
            set session_replication_role = replica;
            update audit.audit_log set role = 'Doctor' where entity = 'test.edge' and at = '2027-01-10T00:00:00+05:30';
            reset session_replication_role;
            """);
        Assert.Equal([true, false], (await RowsAsync(admin, "", "2027-01-10", "2027-01-10")).Select(r => r.GetProperty("intact").GetBoolean()));
    }

    [Fact]
    public async Task The_database_function_keeps_to_the_site_and_gives_nothing_without_one()
    {
        await RegistrarAsync(SessionEnvironment.Site2);
        async Task<long> RowsAsync(string scope, Guid? site)
        {
            await using var connection = new NpgsqlConnection(env.Database.App);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand($"""
                select set_config('app.scope', '{scope}', true), set_config('app.site_id', '{site}', true);
                select count(*) from audit.search_rows('2020-01-01', '2030-01-01', '{SessionEnvironment.Site2}', null, null, null, null, null, 10)
                """, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            await reader.NextResultAsync(TestContext.Current.CancellationToken);
            await reader.ReadAsync(TestContext.Current.CancellationToken);
            return reader.GetInt64(0);
        }

        Assert.True(await RowsAsync("site", SessionEnvironment.Site2) > 0);
        Assert.True(await RowsAsync("all", null) > 0);
        Assert.Equal(0, await RowsAsync("site", SessionEnvironment.Site1));
        Assert.Equal(0, await RowsAsync("site", null));
        Assert.Equal(0, await RowsAsync("", null));
    }

    [Fact]
    public async Task An_update_names_its_fields_and_nothing_of_their_values()
    {
        await Sql.ExecuteAsync(env.Database.Superuser, $$"""
            insert into audit.audit_log (id, at, role, site_id, action, entity, before, after)
            values (gen_random_uuid(), '2027-02-10T10:00:00+05:30', 'Nurse', '{{SessionEnvironment.Site1}}', 'update', 'test.fields', '{"zone": "old-value"}', '{"zone": "new-value", "note": "typed text"}')
            """);
        var response = await (await env.CentralAsync("Admin")).GetAsync(Path("", "2027-02-10", "2027-02-10"));
        var raw = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"fields\":[\"note\",\"zone\"]", raw, StringComparison.Ordinal);
        Assert.DoesNotMatch("old-value|new-value|typed text", raw);
    }

    /// <summary>
    /// An action without a kind is never found by a filter, and one without words shows as code. The names are read from the source.
    /// Where the source builds a name, the possible names stand here; a new place that builds one fails the test.
    /// </summary>
    [Fact]
    public void Every_action_in_the_code_belongs_to_one_kind_and_has_words()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(System.IO.Path.Combine(root!.FullName, "TriageHub.slnx")))
        {
            root = root.Parent;
        }

        var sources = Directory.EnumerateFiles(System.IO.Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories).ToDictionary(f => System.IO.Path.GetFileName(f) + f, File.ReadAllText);
        Assert.Equal(["AuditInterceptor.cs", "AuditWriter.cs", "ControlEndpoints.cs", "ReportEndpoints.cs", "SafetyEndpoints.cs", "SetupEndpoints.cs"],
            sources.Where(f => Built().IsMatch(f.Value)).Select(f => f.Key[..(f.Key.IndexOf(".cs", StringComparison.Ordinal) + 3)]).Order(StringComparer.Ordinal));
        var named = sources.Values.SelectMany(t => Entry().Matches(t).Select(m => m.Groups[1].Value))
            .Concat(["staff.blocked", "staff.unblocked", "report.opened", "report.forwarded", "safety.comment", "safety.reviewing", "safety.closed", "safety.reopened"]).Distinct().ToList();
        Assert.All(new[] { "staff.password_reset", "trial.change_decided", "research.query.answer" }, a => Assert.Contains(a, named));
        Assert.All(named.Concat(["insert", "update", "delete"]), a => Assert.Single(AuditSearchEndpoints.Kinds, k => Regex.IsMatch(a, k.Value)));

        var words = string.Concat(new[] { "audit.ts", "timeline.ts" }.Select(f => File.ReadAllText(System.IO.Path.Combine(root.FullName, "web/src/app/features/timeline", f))));
        Assert.All(named.Where(a => a != "record.view"), a => Assert.Contains($"'{a}':", words, StringComparison.Ordinal));
    }

    [GeneratedRegex("(?:AuditEntry|ChangeAsync|AuditAsync|Entry|new)\\((?:[a-zA-Z_.]+(?:<AuditWriter>\\(\\))?, |scope\\.ServiceProvider, )*\"([a-z_]+\\.[a-z_.]+)\", ")]
    private static partial Regex Entry();

    [GeneratedRegex("AuditEntry\\((?!\")")]
    private static partial Regex Built();

    /// <summary>A person at the desk with a name of their own, and the visit that they registered.</summary>
    private async Task<(Browser Desk, string Name, Guid Arrival)> RegistrarAsync(Guid site)
    {
        var name = $"Reg{Guid.NewGuid():N}"[..14];
        var desk = await SignedInAsync("DEO", site, name);
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        return (desk, name, arrival);
    }

    private async Task<Browser> SignedInAsync(string role, Guid site, string name)
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, "laptop");
        var staff = await env.NewStaffAsync(role, site);
        await Sql.ExecuteAsync(env.Database.Superuser, $"update identity.staff set display_name = '{name}' where id = '{staff}'");
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private string Path(string filters, string? from = null, string? to = null)
    {
        var today = env.Clock.GetUtcNow().ToOffset(TimeSpan.FromHours(5.5)).ToString("yyyy-MM-dd", null);
        return $"/api/v1/audit/search?from={from ?? today}&to={to ?? today}{filters}";
    }

    private async Task<List<JsonElement>> RowsAsync(Browser browser, string filters, string? from = null, string? to = null)
    {
        var response = await browser.GetAsync(Path(filters, from, to));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await Browser.JsonAsync(response)).GetProperty("rows").EnumerateArray()];
    }

    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
