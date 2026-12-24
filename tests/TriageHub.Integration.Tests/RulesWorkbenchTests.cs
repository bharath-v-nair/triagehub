using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>
/// S12 rules workbench (ADR 0035): a version is published only with every golden case green on the server and the sign-off
/// of a second person, and publishing changes no site.
/// </summary>
public sealed class RulesWorkbenchTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>, IAsyncLifetime
{
    private const string Spo2 = "spo2_less_than_95_percent";

    /// <summary>One draft is open at a time, so each test starts with none and version 2 as the newest.</summary>
    public async ValueTask InitializeAsync()
    {
        await Sql.ExecuteAsync(env.Database.Superuser, "delete from rules.draft; delete from rules.rule_version where version_no > 2");
        env.Clock.Now = new DateTimeOffset(2026, 12, 10, 8, 30, 0, TimeSpan.Zero);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_changed_limit_goes_from_draft_to_a_published_version_and_reaches_no_site()
    {
        var (author, pi) = (await CentralAsync("ClinicalArchitect"), await CentralAsync("PI"));
        var id = await StartAsync(author);
        Assert.Equal("draft_open", await CodeAsync(await author.PostAsync("/api/v1/rules/draft", new { }), HttpStatusCode.Conflict));
        Assert.Equal("nothing_changed", await CodeAsync(await author.PostAsync("/api/v1/rules/draft/submit", new { }), HttpStatusCode.Conflict));

        await OkAsync(EditAsync(author, 93, "SpO2 <93%"));
        await AcceptFailuresAsync(author, id);
        await OkAsync(author.PostAsync("/api/v1/rules/draft/submit", new { }));
        Assert.Equal("waits_for_sign_off", await CodeAsync(await EditAsync(author, 92, "SpO2 <92%"), HttpStatusCode.Conflict));
        Assert.Equal("second_person", await CodeAsync(await SignAsync(author, "publish"), HttpStatusCode.Forbidden));

        await OkAsync(SignAsync(pi, "publish"));
        var list = await JsonAsync(pi, "/api/v1/rules/versions");
        var newest = list.GetProperty("versions")[0];
        Assert.Equal((3, "published", 0, 393), (newest.GetProperty("versionNo").GetInt32(), newest.GetProperty("status").GetString(),
            newest.GetProperty("sitesInEffect").GetInt32(), newest.GetProperty("goldenCases").GetInt32()));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("draft").ValueKind);
        var published = await JsonAsync(pi, $"/api/v1/rules/versions/{id}");
        Assert.Equal((93m, "SpO2 <93%"), Limit(published));
        Assert.Equal(id, await ScalarAsync<Guid>("select id from rules.rule_version where version_no = 3 and (definition->>'versionNo')::int = 3 and retriage_minutes = definition->'retriageMinutes'"));
        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from rules.site_rule_rollout where rule_version_id = '{id}'"));

        // Who did what is in the audit log, with the numbers and without the reason's free text.
        Assert.Equal("rules.draft_edit,rules.publish", await ScalarAsync<string>($"""
            select string_agg(distinct action, ',' order by action) from audit.audit_log
             where entity_id = '{id}' and actor_id is not null and action in ('rules.draft_edit', 'rules.publish')
            """));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from audit.audit_log where coalesce(before::text, '') || coalesce(after::text, '') like '%newer evidence%'"));
    }

    [Fact]
    public async Task A_draft_with_a_red_golden_case_is_not_published_and_goes_back_with_a_note()
    {
        var (author, second) = (await CentralAsync("ClinicalArchitect"), await CentralAsync("ClinicalArchitect"));
        var id = await StartAsync(author);
        await OkAsync(EditAsync(author, 93, "SpO2 <93%"));
        await OkAsync(author.PostAsync("/api/v1/rules/draft/submit", new { }));
        Assert.Equal("golden_cases_failed", await CodeAsync(await SignAsync(second, "publish"), HttpStatusCode.Conflict));
        Assert.Equal(2L, await ScalarAsync<long>("select max(version_no)::bigint from rules.rule_version"));

        Assert.Equal(HttpStatusCode.BadRequest, (await SignAsync(second, "return")).StatusCode); // a return says why
        await OkAsync(SignAsync(second, "return", "Two cases are red"));
        Assert.Equal("Two cases are red", (await JsonAsync(author, "/api/v1/rules/versions")).GetProperty("draft").GetProperty("returnNote").GetString());

        // Undo puts the rule back, and a draft that changes nothing cannot be submitted.
        await OkAsync(DeleteAsync(author, $"/api/v1/rules/draft/rules/{Spo2}"));
        Assert.Equal((95m, "SpO2 <95%"), Limit(await JsonAsync(author, $"/api/v1/rules/versions/{id}")));
        Assert.Equal("nothing_changed", await CodeAsync(await author.PostAsync("/api/v1/rules/draft/submit", new { }), HttpStatusCode.Conflict));
        await OkAsync(DeleteAsync(author, "/api/v1/rules/draft"));
        await StartAsync(author);
    }

    [Theory]
    [InlineData(Spo2, 0, 93, "SpO2 <95%", null, "why", "label_not_the_limit")] // the nurse would read the old limit
    [InlineData(Spo2, 0, 93, null, null, "why", "label_not_the_limit")]
    [InlineData(Spo2, 0, 93, "SpO2 under 95%", null, "why", "label_not_the_limit")] // other words, still the old number
    [InlineData(Spo2, 0, 95, "SpO2 <85%", null, "why", "label_not_the_limit")] // the label alone moves
    [InlineData(Spo2, 0, 93, "Low SpO2", null, "why", "label_not_the_limit")] // the number is gone
    [InlineData("gap_child_6_to_12_sbp", 1, 9, null, null, "why", "invalid_change")] // an age split is no limit
    [InlineData(Spo2, 0, 93, "SpO2 <93%", null, " ", "invalid_change")]
    [InlineData(Spo2, 7, 93, "SpO2 <93%", null, "why", "invalid_change")] // the rule has one limit
    [InlineData(Spo2, 0, -1, "SpO2 <-1%", null, "why", "invalid_change")]
    [InlineData(Spo2, 0, 95, "SpO2 <95%", null, "why", "invalid_change")] // nothing changes
    [InlineData(Spo2, 0, 93, "SpO2 <93%", "black", "why", "invalid_change")] // no rule ever suggests black
    [InlineData("no_such_rule", 0, 93, null, null, "why", "not_found")]
    public async Task An_edit_that_makes_no_sense_is_refused(string rule, int index, int value, string? label, string? zone, string reason, string code)
    {
        var author = await CentralAsync("ClinicalArchitect");
        await StartAsync(author);
        var response = await author.SendAsync(HttpMethod.Put, $"/api/v1/rules/draft/rules/{rule}", new { limits = new[] { new { index, value } }, label, zone, reason });
        Assert.Equal(code, (await Browser.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Nobody_signs_their_own_edit_or_a_draft_that_changed_after_they_read_it()
    {
        var (author, second) = (await CentralAsync("ClinicalArchitect"), await CentralAsync("ClinicalArchitect"));
        await StartAsync(author);
        // A second architect who could edit could then sign their own edit.
        Assert.Equal("not_the_author", await CodeAsync(await EditAsync(second, 93, "SpO2 <93%"), HttpStatusCode.Forbidden));
        Assert.Equal("not_the_author", await CodeAsync(await second.PostAsync("/api/v1/rules/draft/submit", new { }), HttpStatusCode.Forbidden));
        await OkAsync(EditAsync(author, 93, "SpO2 <93%"));
        await OkAsync(author.PostAsync("/api/v1/rules/draft/submit", new { }));
        var read = await RevisionAsync();
        await OkAsync(SignAsync(second, "return", "Once more"));
        await OkAsync(EditAsync(author, 80, "SpO2 <80%"));
        await OkAsync(author.PostAsync("/api/v1/rules/draft/submit", new { }));
        Assert.Equal("draft_changed", await CodeAsync(await SignAsync(second, "publish", null, read), HttpStatusCode.Conflict));
        await OkAsync(SignAsync(second, "return", "Once more"));
        Assert.Equal("draft_changed", await CodeAsync(
            await author.SendAsync(HttpMethod.Put, "/api/v1/rules/draft/cases/any", new { reason = "why", revision = read.Revision }), HttpStatusCode.Conflict));
        await OkAsync(DeleteAsync(second, "/api/v1/rules/draft")); // a colleague may discard it
    }

    [Theory]
    [InlineData("PI", HttpStatusCode.OK)]
    [InlineData("Coordinator", HttpStatusCode.Forbidden)]
    [InlineData("Admin", HttpStatusCode.Forbidden)]
    public async Task Only_the_clinical_architect_writes_rules(string role, HttpStatusCode read)
    {
        var browser = await CentralAsync(role);
        Assert.Equal(read, (await browser.GetAsync("/api/v1/rules/versions")).StatusCode);
        Assert.Equal(read, (await browser.GetAsync($"/api/v1/rules/versions/{Version2}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync("/api/v1/rules/draft", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await EditAsync(browser, 93, "SpO2 <93%")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(browser, "/api/v1/rules/draft")).StatusCode);
    }

    [Fact]
    public async Task The_database_itself_keeps_published_versions_and_the_second_person()
    {
        var author = await CentralAsync("ClinicalArchitect");
        var id = await StartAsync(author);
        await OkAsync(EditAsync(author, 93, "SpO2 <93%"));
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, Publish(id, Guid.NewGuid())); // not submitted
        await OkAsync(author.PostAsync("/api/v1/rules/draft/submit", new { }));
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, Publish(id, await ScalarAsync<Guid>($"select author_id from rules.draft where id = '{id}'")));
        await RefusedAsync(PostgresErrorCodes.RestrictViolation, $"update rules.draft set definition = '{{}}' where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.InsufficientPrivilege, $"update rules.draft set author_id = gen_random_uuid() where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.InsufficientPrivilege, $"delete from rules.draft where id = '{id}'");
        await RefusedAsync(PostgresErrorCodes.InsufficientPrivilege, "update rules.rule_version set definition = '{}'");
        await RefusedAsync(PostgresErrorCodes.InsufficientPrivilege, "insert into rules.rule_version select gen_random_uuid(), rule_set, 9, status, definition, retriage_minutes, published_at from rules.rule_version limit 1");
    }

    private static readonly Guid Version2 = Guid.Parse("01930000-0010-7000-8000-000000000002");

    private static string Publish(Guid id, Guid signer) => $"select rules.publish_draft('{id}', '{signer}', 'x', now(), 393)";

    private async Task RefusedAsync(string sqlState, string sql) =>
        Assert.Equal(sqlState, (await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(env.Database.App, sql))).SqlState);

    private Task<T> ScalarAsync<T>(string sql) => Sql.ScalarAsync<T>(env.Database.Superuser, sql);

    private async Task<Browser> CentralAsync(string role)
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Clock.Now))).StatusCode);
        return browser;
    }

    private static async Task<Guid> StartAsync(Browser author)
    {
        var response = await author.PostAsync("/api/v1/rules/draft", new { });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> EditAsync(Browser author, int value, string label) =>
        author.SendAsync(HttpMethod.Put, $"/api/v1/rules/draft/rules/{Spo2}", new { limits = new[] { new { index = 0, value } }, label, reason = "newer evidence" });

    private static Task<HttpResponseMessage> DeleteAsync(Browser browser, string path) => browser.SendAsync(HttpMethod.Delete, path);

    private async Task<HttpResponseMessage> SignAsync(Browser browser, string decision, string? note = null) =>
        await SignAsync(browser, decision, note, await RevisionAsync());

    private static Task<HttpResponseMessage> SignAsync(Browser browser, string decision, string? note, (Guid Id, int Revision) read) =>
        browser.PostAsync("/api/v1/rules/draft/sign-off", new { decision, note, draftId = read.Id, revision = read.Revision });

    private async Task<(Guid Id, int Revision)> RevisionAsync() =>
        (await ScalarAsync<Guid>("select id from rules.draft where status in ('editing', 'submitted')"),
            await ScalarAsync<int>("select revision from rules.draft where status in ('editing', 'submitted')"));

    /// <summary>Accepts the draft's result for each case the change turns red; at least one must.</summary>
    private async Task AcceptFailuresAsync(Browser author, Guid id)
    {
        var version = await JsonAsync(author, $"/api/v1/rules/versions/{id}");
        // Only a case that answers SpO2 with 93 or 94 can change.
        var changed = version.GetProperty("cases").EnumerateArray()
            .Where(c => c.GetProperty("firedRules").EnumerateArray().Any(r => r.GetString() == Spo2)
                && c.GetProperty("inputs").GetProperty("spo2").GetDecimal() >= 93).Select(c => c.GetProperty("id").GetString()).ToList();
        Assert.NotEmpty(changed);
        foreach (var c in changed)
        {
            await OkAsync(author.SendAsync(HttpMethod.Put, $"/api/v1/rules/draft/cases/{c}", new { reason = "newer evidence", revision = (await RevisionAsync()).Revision }));
        }
    }

    private static (decimal Value, string? Label) Limit(JsonElement version)
    {
        var rule = version.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("id").GetString() == Spo2);
        return (rule.GetProperty("limits")[0].GetProperty("value").GetDecimal(), rule.GetProperty("label").GetString());
    }

    private static async Task<JsonElement> JsonAsync(Browser browser, string path) => await Browser.JsonAsync(await browser.GetAsync(path));

    private static async Task OkAsync(Task<HttpResponseMessage> call)
    {
        var response = await call;
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty("code").GetString();
    }
}
