using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// ADR 0023 §6: per-triager lowering rates are an API query for the ClinicalArchitect role only. Each triager is a stable
/// per-site code ("Nurse 01"), never a name or a user id; the same lowering rule and exclusions as the overview. This class
/// owns its database, so the counts and the numbering are exact.
/// </summary>
public sealed class TriagerLoweringTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Path = "/api/v1/overview/triagers";
    private const string ViewAudits = "select count(*) from audit.audit_log where action = 'record.view' and entity = 'trial.triager_lowering'";
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, Ist);

    [Fact]
    public async Task Each_triager_has_a_stable_site_code_and_their_own_counts_with_the_overview_exclusions()
    {
        await PeriodsAsync();
        var november = new DateTimeOffset(2026, 11, 20, 10, 0, 0, Ist);
        var staffA = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var early = await SiteAsync(SessionEnvironment.Site1, november.AddMinutes(-5));

        // Nurse A triages first at site 1 (in the control period), so she is Nurse 01 there; Nurse B is Nurse 02.
        await early.TriageAsync(november, "yellow", "green", "remeasured_normal", by: await SignedInAsync(SessionEnvironment.Site1, "Nurse", november, staff: staffA));
        var nurseA = await SignedInAsync(SessionEnvironment.Site1, "Nurse", Now.AddMinutes(-12), staff: staffA);
        var nurseB = await SignedInAsync(SessionEnvironment.Site1, "Nurse", Now.AddMinutes(-12));
        var site1 = await SiteAsync(SessionEnvironment.Site1, Now.AddMinutes(-12));
        var site2 = await SiteAsync(SessionEnvironment.Site2, Now.AddMinutes(-12));
        await site1.TriageAsync(Now.AddMinutes(-11), "yellow", "yellow", by: nurseB);
        await site1.TriageAsync(Now.AddMinutes(-10), "yellow", "green", "wrong_reading", by: nurseA);
        await site1.TriageAsync(Now.AddMinutes(-10), "incomplete", "green", by: nurseA);                             // no reason: other
        await site1.TriageAsync(Now.AddMinutes(-10), "yellow", "green", "doctor_advised", by: nurseB, training: true); // left out
        await site1.TriageAsync(Now.AddMinutes(-5), "red", "green", "doctor_advised", role: "Doctor", inputs: TriageTests.Inputs(i => i["heartRate"] = 130));
        await site1.StubTriageMergedLateAsync(Now.AddMinutes(-5), "yellow", "green", "normal_for_patient");           // counted once
        await site2.TriageAsync(Now.AddMinutes(-5), "green", "red");

        var architect = await CentralAsync("ClinicalArchitect");
        var audited = await ScalarAsync(ViewAudits);
        var first = await GetAsync(architect);
        Assert.Equal(audited + 1, await ScalarAsync(ViewAudits));

        // Period 0 (control, November) and period 1 (now); the planned period has no figures.
        Assert.Equal(["Nurse 01: 1/1 remeasured_normal=1"], Triagers(first, SessionEnvironment.Site1, 0));
        Assert.Equal(
            ["Doctor 01: 1/1 doctor_advised=1", "Nurse 01: 2/2 other=1 wrong_reading=1", "Nurse 02: 1/0", "Nurse 03: 1/1 normal_for_patient=1"],
            Triagers(first, SessionEnvironment.Site1, 1));
        Assert.Empty(Triagers(first, SessionEnvironment.Site1, 2));
        // Each site numbers its own staff.
        Assert.Equal(["Nurse 01: 1/0"], Triagers(first, SessionEnvironment.Site2, 1));

        // A nurse who triages later takes the next number; nobody else's code moves.
        var nurseC = await SignedInAsync(SessionEnvironment.Site1, "Nurse", Now.AddMinutes(-1));
        await site1.TriageAsync(Now.AddMinutes(-1), "yellow", "green", "clinical_judgement", "Settled on review", by: nurseC);
        env.Clock.Now = Now.ToUniversalTime();
        var second = await GetAsync(architect);
        Assert.Equal(
            ["Doctor 01: 1/1 doctor_advised=1", "Nurse 01: 2/2 other=1 wrong_reading=1", "Nurse 02: 1/0", "Nurse 03: 1/1 normal_for_patient=1",
             "Nurse 04: 1/1 clinical_judgement=1"],
            Triagers(second, SessionEnvironment.Site1, 1));

        // A triage performed in November but synced only now (offline) does not put its nurse ahead of anyone: numbering
        // follows the server's receipt, so she is Nurse 05 and the others keep their codes.
        var nurseD = await SignedInAsync(SessionEnvironment.Site1, "Nurse", Now.AddMinutes(-1));
        await site1.TriageAsync(new DateTimeOffset(2026, 11, 21, 9, 0, 0, Ist), "yellow", "yellow", by: nurseD, receivedAt: Now.AddMinutes(-1));
        var third = await GetAsync(architect);
        Assert.Contains("Nurse 05: 1/0", Triagers(third, SessionEnvironment.Site1, 0).Concat(Triagers(third, SessionEnvironment.Site1, 1)));
        Assert.Subset(Triagers(third, SessionEnvironment.Site1, 1).ToHashSet(), Triagers(second, SessionEnvironment.Site1, 1).ToHashSet());
        Assert.Equal(["Nurse 01: 1/1 remeasured_normal=1"], Triagers(third, SessionEnvironment.Site1, 0).Where(t => t.StartsWith("Nurse 01", StringComparison.Ordinal)));

        // A day later (a wider window, a new session) the codes are the same.
        var tomorrow = await GetAsync(await CentralAsync("ClinicalArchitect", Now.AddDays(1)), Now.AddDays(1));
        Assert.Equal(Triagers(third, SessionEnvironment.Site1, 1), Triagers(tomorrow, SessionEnvironment.Site1, 1));
        Assert.Equal(Triagers(third, SessionEnvironment.Site1, 0), Triagers(tomorrow, SessionEnvironment.Site1, 0));

        // No name, user id, staff field or note: a code is all that identifies a triager.
        var text = tomorrow.GetRawText();
        Assert.Empty(LoweringRateTests.FieldNames(tomorrow).Intersect(["triagedBy", "staffId", "userName", "name", "overrideNote", "arrivalId"]));
        Assert.DoesNotContain("user.", text);
        Assert.DoesNotContain("Settled", text);
        foreach (var id in await StaffIdsAsync())
        {
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("Coordinator")]
    [InlineData("PI")]
    [InlineData("Biostatistician")]
    [InlineData("Admin")]
    public async Task Other_central_roles_get_403(string role)
    {
        var response = await (await CentralAsync(role)).GetAsync(Path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("Nurse")]
    [InlineData("Doctor")]
    public async Task Site_roles_get_403(string role)
    {
        var browser = await SignedInAsync(SessionEnvironment.Site1, role, Now);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Path)).StatusCode);
    }

    /// <summary>One site-period's triagers as "Code: triages/lowered code=n…", sorted.</summary>
    private static List<string> Triagers(JsonElement body, Guid siteId, int period)
    {
        var site = body.GetProperty("sites").EnumerateArray().Single(s => s.GetProperty("siteId").GetGuid() == siteId);
        var cell = site.GetProperty("periods").EnumerateArray().SingleOrDefault(p => p.GetProperty("index").GetInt32() == period);
        if (cell.ValueKind == JsonValueKind.Undefined)
        {
            return [];
        }

        return [.. cell.GetProperty("triagers").EnumerateArray().Select(t =>
        {
            var reasons = t.GetProperty("reasons").EnumerateObject().ToList();
            Assert.Equal(6, reasons.Count);
            var used = reasons.Where(r => r.Value.GetInt32() > 0).Select(r => $" {r.Name}={r.Value.GetInt32()}").Order();
            return $"{t.GetProperty("triager").GetString()}: {t.GetProperty("triages").GetInt32()}/{t.GetProperty("lowered").GetInt32()}{string.Concat(used)}";
        }).Order()];
    }

    private async Task<JsonElement> GetAsync(Browser browser, DateTimeOffset? at = null)
    {
        env.Clock.Now = (at ?? Now).ToUniversalTime();
        var response = await browser.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    /// <summary>Two sites: Period 0 control in November, Period 1 TriageHub in December (now), Period 2 planned.</summary>
    private async Task PeriodsAsync()
    {
        var rows = new[] { SessionEnvironment.Site1, SessionEnvironment.Site2 }.SelectMany(site => new[]
        {
            $"('{site}', 0, 'control', '2026-11-01', '2026-11-30', false)",
            $"('{site}', 1, 'triagehub', '2026-12-01', '2026-12-31', false)",
            $"('{site}', 2, 'triagehub', '2027-01-01', '2027-01-31', false)",
        });
        await Sql.ExecuteAsync(env.Database.Superuser,
            $"insert into trial.site_mode_period (site_id, period_index, planned_mode, planned_starts_on, planned_ends_on, is_synthetic) values {string.Join(", ", rows)}");
    }

    private async Task<LoweringRateTests.Site> SiteAsync(Guid siteId, DateTimeOffset at) => new(env, siteId,
        await SignedInAsync(siteId, "DEO", at, "desk"), await SignedInAsync(siteId, "Nurse", at), await SignedInAsync(siteId, "Doctor", at));

    private async Task<Browser> SignedInAsync(Guid siteId, string role, DateTimeOffset at, string kind = "tablet", Guid? staff = null)
    {
        env.Clock.Now = at.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(siteId, kind);
        staff ??= await env.NewStaffAsync(role, siteId);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff.Value))).StatusCode);
        return browser;
    }

    private async Task<Browser> CentralAsync(string role, DateTimeOffset? at = null)
    {
        var now = at ?? Now;
        env.Clock.Now = now.ToUniversalTime();
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync(role, null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(now))).StatusCode);
        return browser;
    }

    private async Task<List<Guid>> StaffIdsAsync()
    {
        var ids = new List<Guid>();
        await using var connection = new Npgsql.NpgsqlConnection(env.Database.Superuser);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("select distinct triaged_by from triage.triage", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private async Task<long> ScalarAsync(string sql) => Convert.ToInt64(await Sql.ScalarAsync<object>(env.Database.Superuser, sql));
}
