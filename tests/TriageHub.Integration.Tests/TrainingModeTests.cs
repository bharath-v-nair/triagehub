using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TriageHub.BuildingBlocks.Platform;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Training mode (S17, ADR 0043): made-up patients are scored by the rules in effect and saved apart. Each place that shows,
/// counts or copies real patients is read before and after a nurse practises, and must say exactly the same.
/// </summary>
public sealed class TrainingModeTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Practice = "/api/v1/training/practice";
    private const string Check = "/api/v1/training/network-check";

    private CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<Browser> StaffAsync(string role, string kind = "tablet", Guid? site = null) => (await StaffOnDeviceAsync(role, kind, site)).Browser;

    private async Task<(Browser Browser, Guid Staff, Guid Device)> StaffOnDeviceAsync(string role, string kind = "tablet", Guid? site = null)
    {
        var at = site ?? SessionEnvironment.Site1;
        var (browser, device) = await env.DeviceBrowserAsync(at, kind);
        var staff = await env.NewStaffAsync(role, at);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff, device);
    }

    /// <summary>The cases as the code holds them, answers included; the API never sends those.</summary>
    private static JsonArray Cases()
    {
        using var stream = typeof(TriageHub.Modules.Trial.TrialModule).Assembly.GetManifestResourceStream("TriageHub.PracticeCases.json")!;
        return JsonNode.Parse(stream)!.AsArray();
    }

    private static JsonObject Inputs(string caseId) => Cases().Single(c => (string)c!["id"]! == caseId)!["inputs"]!.DeepClone().AsObject();

    private static async Task<JsonElement> TryAsync(Browser who, string caseId, string zone, JsonObject? inputs = null)
    {
        var response = await who.SendAsync(HttpMethod.Post, $"{Practice}/{caseId}", new { inputs = inputs ?? Inputs(caseId), confirmedZone = zone }, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static async Task PractiseEverythingAsync(Browser nurse)
    {
        foreach (var practice in Cases())
        {
            await TryAsync(nurse, (string)practice!["id"]!, "red");
        }
    }

    [Theory]
    [InlineData("fever-adult", "green")]
    [InlineData("chest-pain", "red")]
    [InlineData("abdominal-pain", "yellow")]
    [InlineData("child-fast-breathing", "red")]
    [InlineData("pregnant-high-bp", "red")]
    [InlineData("minor-head-injury", "yellow")]
    public async Task A_practice_patient_gets_the_zone_of_the_rules_in_effect(string caseId, string zone)
    {
        var nurse = await StaffAsync("Nurse");

        var result = await TryAsync(nurse, caseId, zone);

        Assert.Equal(zone, result.GetProperty("expectedZone").GetString());
        Assert.True(result.GetProperty("passed").GetBoolean(), result.GetRawText());
        var cases = (await Browser.JsonAsync(await nurse.GetAsync(Practice))).GetProperty("cases").EnumerateArray().ToList();
        Assert.Equal([caseId], cases.Where(c => c.GetProperty("passed").GetBoolean()).Select(c => c.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task A_wrong_zone_or_a_wrong_reading_does_not_pass_and_the_answer_names_the_reading()
    {
        var (nurse, staff, _) = await StaffOnDeviceAsync("Nurse");

        Assert.False((await TryAsync(nurse, "chest-pain", "yellow")).GetProperty("passed").GetBoolean());
        var inputs = Inputs("fever-adult");
        inputs["heartRate"] = 48; // digits swapped
        inputs["complaints"] = new JsonArray("fever", "headache");
        inputs["temperatureC"] = 37.6; // the same reading, rounded
        var result = await TryAsync(nurse, "fever-adult", "green", inputs);

        Assert.False(result.GetProperty("passed").GetBoolean());
        Assert.Equal(["heartRate 84 48", "complaints  headache"], result.GetProperty("differences").EnumerateArray()
            .Select(d => $"{d.GetProperty("field")} {d.GetProperty("given")} {d.GetProperty("entered")}"));
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from trial.practice_attempt where staff_id = '{staff}' and passed"));
        Assert.Equal("2", await env.ScalarAsync($"select count(*) from trial.practice_attempt where staff_id = '{staff}'"));
    }

    [Fact]
    public async Task The_list_does_not_give_the_answers_away()
    {
        var body = await (await (await StaffAsync("Doctor", "workstation")).GetAsync(Practice)).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("chest-pain", body);
        Assert.DoesNotContain("inputs", body);
        Assert.DoesNotContain("zone", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bad_requests_and_other_roles_are_refused()
    {
        var nurse = await StaffAsync("Nurse");
        async Task<HttpStatusCode> Post(Browser who, string path, object body) => (await who.SendAsync(HttpMethod.Post, path, body, activity: true)).StatusCode;

        Assert.Equal(HttpStatusCode.NotFound, await Post(nurse, $"{Practice}/no-such-case", new { inputs = Inputs("chest-pain"), confirmedZone = "red" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(nurse, $"{Practice}/chest-pain", new { inputs = Inputs("chest-pain"), confirmedZone = "black" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(nurse, $"{Practice}/chest-pain", new { confirmedZone = "red" }));
        Assert.Equal(HttpStatusCode.Forbidden, await Post(await StaffAsync("DEO", "desk"), $"{Practice}/chest-pain", new { inputs = Inputs("chest-pain"), confirmedZone = "red" }));
        var central = await env.CentralAsync("FieldCoordinator");
        Assert.Equal(HttpStatusCode.Forbidden, (await central.GetAsync(Practice)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await Post(central, Check, new { sent = 20, failed = 0, p95Ms = 90 }));
    }

    [Theory]
    [InlineData(20, 0, 180, true)]
    [InlineData(20, 0, 500, true)]
    [InlineData(20, 0, 501, false)] // slow
    [InlineData(20, 1, 180, false)] // one request lost
    public async Task A_connection_check_is_saved_for_the_device_it_ran_on(int sent, int failed, int p95, bool passed)
    {
        var (desk, _, device) = await StaffOnDeviceAsync("DEO", "desk");

        Assert.Equal(HttpStatusCode.OK, (await desk.SendAsync(HttpMethod.Post, Check, new { sent, failed, p95Ms = p95 }, activity: true)).StatusCode);

        Assert.Equal(passed, (await Browser.JsonAsync(await desk.GetAsync(Practice))).GetProperty("lastCheck").GetProperty("passed").GetBoolean());
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from trial.network_check where device_id = '{device}' and passed = {passed}"));
    }

    [Theory]
    [InlineData(5, 0, 180)] // too few requests to mean anything
    [InlineData(20, 21, 180)]
    [InlineData(20, 20, 180)] // no answer, yet a time
    [InlineData(20, 0, null)]
    public async Task A_connection_check_that_does_not_add_up_is_refused(int sent, int failed, int? p95)
    {
        var desk = await StaffAsync("DEO", "desk");
        Assert.Equal(HttpStatusCode.BadRequest, (await desk.SendAsync(HttpMethod.Post, Check, new { sent, failed, p95Ms = p95 }, activity: true)).StatusCode);
    }

    /// <summary>One line per place that shows, counts or copies patients.</summary>
    [Theory]
    [InlineData("Nurse", "tablet", "/board")]
    [InlineData("Nurse", "tablet", "/board/retriage")]
    [InlineData("Nurse", "tablet", "/changes?since=0")]
    [InlineData("DEO", "desk", "/patients/search")]
    [InlineData("DEO", "desk", "/pulse")]
    [InlineData("HospitalManager", "desk", "/hospital/today")]
    [InlineData("HospitalManager", "desk", "/reports")]
    [InlineData("HospitalManager", "desk", "/research/site-queries")]
    [InlineData("Doctor", "workstation", "/ai/data/status")]
    [InlineData("display", "display", "/display")]
    [InlineData("display", "display", "/display/changes?since=0")]
    [InlineData("display", "wall_board", "/wall-board")]
    [InlineData("central", "Coordinator", "/overview/sites")]
    [InlineData("central", "ClinicalArchitect", "/overview/triagers")]
    [InlineData("central", "Analyst", "/research/copy")]
    [InlineData("central", "Analyst", "/research/quality")]
    [InlineData("central", "Analyst", "/research/quality/findings?check=duplicate_registration")]
    public async Task Practice_changes_nothing_in(string who, string kind, string path)
    {
        var nurse = await StaffAsync("Nurse");
        var desk = await StaffAsync("DEO", "desk");
        var (real, _, _) = await LiveUpdateTests.RegisterAsync(desk); // so the place has something to show
        await LiveUpdateTests.TriageAsync(nurse, real, env.Clock.GetUtcNow());
        var reader = who switch
        {
            "central" => await env.CentralAsync(kind),
            "display" => (await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind)).Browser,
            _ => await StaffAsync(who, kind),
        };
        var before = await ReadAsync(reader, path);

        await PractiseEverythingAsync(nurse);

        Assert.Equal(before, await ReadAsync(reader, path));
    }

    private async Task<string> ReadAsync(Browser reader, string path)
    {
        // As the background jobs would: every waiting event goes out, and the research copy is made again.
        while (await env.Api.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Cancel) > 0)
        {
        }

        if (path.StartsWith("/research/", StringComparison.Ordinal) && !path.Contains("site-queries"))
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.PostAsync("/api/v1/research/copy/refresh")).StatusCode);
        }

        var response = path == "/patients/search" ? await reader.PostAsync("/api/v1" + path, new { q = "practice" }) : await reader.GetAsync("/api/v1" + path);
        var text = await response.Content.ReadAsStringAsync(Cancel);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    /// <summary>The place nobody thought of: no table in the database gets or loses a row, except the practice table and the audit log with its hash chain.</summary>
    [Fact]
    public async Task Practice_adds_rows_to_its_own_table_only()
    {
        var nurse = await StaffAsync("Nurse");
        var before = await CountsAsync();

        await PractiseEverythingAsync(nurse);

        var after = await CountsAsync();
        // The hash chain (ADR 0038) queues each audit row by trigger, and a job links it later: part of the audit log, at any moment.
        var changed = after.Where(t => before[t.Key] != t.Value && !t.Key.StartsWith("audit.chain_", StringComparison.Ordinal)).Select(t => t.Key);
        Assert.Equal(["audit.audit_log", "trial.practice_attempt"], changed.Order(StringComparer.Ordinal));
        Assert.Contains("registration.arrival", after.Keys);
    }

    private async Task<Dictionary<string, string>> CountsAsync()
    {
        var tables = (await env.ScalarAsync("""
            select string_agg(schemaname || '.' || tablename, ',') from pg_tables
             where schemaname not in ('pg_catalog', 'information_schema') and tablename <> '__EFMigrationsHistory'
               and not exists (select from pg_inherits where inhrelid = format('%I.%I', schemaname, tablename)::regclass) -- a partition counts with its table
            """)).Split(',');
        var counts = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            counts[table] = await env.ScalarAsync($"select count(*) from {string.Join('.', table.Split('.').Select(p => $"\"{p}\""))}");
        }

        return counts;
    }

    [Fact]
    public async Task Attempts_and_checks_are_append_only()
    {
        await TryAsync(await StaffAsync("Nurse"), "chest-pain", "red");
        foreach (var sql in new[] { "update trial.practice_attempt set passed = true", "delete from trial.practice_attempt", "delete from trial.network_check" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<object>(env.Database.App, sql, Sql.SiteScope(SessionEnvironment.Site1)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
    }
}
