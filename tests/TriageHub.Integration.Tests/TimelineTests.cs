using System.Net;
using System.Text.Json;
using Npgsql;

namespace TriageHub.Integration.Tests;

/// <summary>S10 patient timeline (ADR 0042): one visit in clinical order, the audit rows of its records, and who may see what of it.</summary>
public sealed class TimelineTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    [Fact]
    public async Task A_late_triage_stands_at_its_clinical_time_and_opening_the_timeline_is_in_it_the_next_time()
    {
        var (arrival, token, doctor) = await VisitAsync();
        var first = await OneAsync(doctor, arrival);

        Assert.Equal((token, "S01", "green"), (Text(first.GetProperty("visit"), "token"), Text(first.GetProperty("visit"), "siteCode"), Text(first.GetProperty("visit"), "zone")));
        var triages = first.GetProperty("events").EnumerateArray().Where(e => Text(e, "kind") is "triaged" or "retriaged").ToList();
        Assert.Equal([("triaged", "yellow"), ("retriaged", "green")], triages.Select(e => (Text(e, "kind"), Text(e.GetProperty("facts"), "zone"))));
        Assert.Equal(("Nurse", "Test Nurse"), (Text(triages[0], "role"), Text(triages[0], "person")));
        Assert.Equal(125, triages[0].GetProperty("facts").GetProperty("inputs").GetProperty("heartRate").GetInt32());
        Assert.Contains("mlc_raised", first.GetProperty("events").EnumerateArray().Select(e => Text(e, "kind")));
        var times = first.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("at").GetDateTimeOffset()).ToList();
        Assert.Equal(times.Order(), times);

        var changes = first.GetProperty("changes").EnumerateArray().ToList();
        Assert.Contains(changes, c => Text(c, "entity") == "registration.arrival" && Text(c, "action") == "insert" && Text(c, "person") == "Test DEO");
        Assert.Equal(2, changes.Count(c => Text(c, "entity") == "triage.triage" && Text(c, "action") == "insert"));
        // An update names the fields that changed; nothing else has fields.
        Assert.All(changes, c => Assert.Equal(Text(c, "action") == "update", c.GetProperty("fields").GetArrayLength() > 0));
        Assert.All(changes, c => Assert.True(c.GetProperty("intact").GetBoolean()));
        Assert.DoesNotContain(changes, c => Text(c, "action") == "timeline.view");

        var opened = Assert.Single((await OneAsync(doctor, arrival)).GetProperty("changes").EnumerateArray(), c => Text(c, "action") == "timeline.view");
        Assert.Equal("Test Doctor", Text(opened, "person"));
    }

    [Fact]
    public async Task Each_role_sees_what_its_question_needs()
    {
        var (arrival, token, doctor) = await VisitAsync();
        var name = await env.ScalarAsync($"select p.name from registration.patient p join registration.arrival a on a.patient_id = p.id where a.id = '{arrival}'");
        Assert.NotEmpty(name);
        var admin = await env.CentralAsync("Admin");
        var architect = await env.CentralAsync("ClinicalArchitect");
        foreach (var (browser, readings, names) in new[] { (doctor, true, true), (admin, false, true), (architect, true, false) })
        {
            var body = await OneAsync(browser, arrival);
            var triage = body.GetProperty("events").EnumerateArray().First(e => Text(e, "kind") == "triaged");
            Assert.Equal(readings, body.GetProperty("readings").GetBoolean());
            Assert.Equal((readings, readings), (triage.GetProperty("facts").TryGetProperty("inputs", out _), triage.GetProperty("facts").TryGetProperty("note", out _)));
            Assert.Equal(names, Text(triage, "person") is not null);
            Assert.Equal("Nurse", Text(triage, "role"));
            Assert.DoesNotContain(name, body.GetRawText(), StringComparison.Ordinal);
        }

        var day = await env.ScalarAsync($"select token_day::text from registration.arrival where id = '{arrival}'");
        foreach (var (browser, query) in new[] { (doctor, ""), (admin, "&site=S01"), (architect, "&site=s01") })
        {
            Assert.Equal(arrival, (await Browser.JsonAsync(await browser.GetAsync($"/api/v1/timeline?day={day}&token={token}{query}"))).GetProperty("arrivalId").GetGuid());
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/v1/timeline?day={day}&token={token}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await architect.GetAsync($"/api/v1/timeline?day={day}&token={token}&site=S02")).StatusCode);

        // A doctor of another hospital finds nothing, also with the hospital's code or the id.
        var other = await SignedInAsync("Doctor", SessionEnvironment.Site2);
        foreach (var path in new[] { $"?day={day}&token={token}&site=S01", $"/{arrival}", $"/{Guid.NewGuid()}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/timeline{path}")).StatusCode);
        }

        List<Browser> refused = [];
        foreach (var role in new[] { "Nurse", "DEO", "HospitalManager" })
        {
            refused.Add(await SignedInAsync(role, SessionEnvironment.Site1));
        }

        foreach (var role in new[] { "PI", "Coordinator", "Biostatistician" })
        {
            refused.Add(await env.CentralAsync(role));
        }

        foreach (var browser in refused)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"/api/v1/timeline/{arrival}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"/api/v1/timeline?day={day}&token={token}&site=S01")).StatusCode);
        }
    }

    [Fact]
    public async Task A_site_role_beside_a_central_one_does_not_open_every_hospital()
    {
        var (arrival, token, _) = await VisitAsync();
        var day = await env.ScalarAsync($"select token_day::text from registration.arrival where id = '{arrival}'");

        // An admin of one hospital who is also a coordinator of the study: central, but not a central admin.
        var coordinator = await env.BothAsync("Coordinator", "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync($"/api/v1/timeline/{arrival}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coordinator.GetAsync($"/api/v1/timeline?day={day}&token={token}&site=S01")).StatusCode);

        // The architect's own view stays the architect's: no name comes with a second role in one hospital.
        foreach (var second in new[] { "Admin", "Doctor" })
        {
            var triage = (await OneAsync(await env.BothAsync("ClinicalArchitect", second), arrival)).GetProperty("events").EnumerateArray().First(e => Text(e, "kind") == "triaged");
            Assert.Null(Text(triage, "person"));
        }
    }

    [Fact]
    public async Task Free_text_about_the_patient_stays_in_the_hospital()
    {
        var (arrival, _, doctor) = await VisitAsync();
        await Sql.ExecuteAsync(env.Database.Superuser, $$"""
            set session_replication_role = replica;
            update triage.triage set remark = 'Son Ravi came', override_note = 'Lowered after rest',
                   inputs = inputs || '{"drugAllergy": "penicillin, says wife Latha", "otherComplaint": "fell at Latha house", "newField": "Latha"}' where arrival_id = '{{arrival}}';
            reset session_replication_role;
            """);
        var own = (await OneAsync(doctor, arrival)).GetRawText();
        Assert.All(new[] { "wife Latha", "Latha house", "Son Ravi", "Lowered after rest" }, t => Assert.Contains(t, own, StringComparison.Ordinal));
        var architect = (await OneAsync(await env.CentralAsync("ClinicalArchitect"), arrival)).GetRawText();
        Assert.All(new[] { "Latha", "Ravi" }, t => Assert.DoesNotContain(t, architect, StringComparison.Ordinal));
        Assert.Contains("heartRate", architect, StringComparison.Ordinal);
        Assert.Contains("Lowered after rest", architect, StringComparison.Ordinal);
        var admin = (await OneAsync(await env.CentralAsync("Admin"), arrival)).GetRawText();
        Assert.All(new[] { "Latha", "Ravi", "Lowered after rest", "heartRate" }, t => Assert.DoesNotContain(t, admin, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Opened_records_and_missing_reasons_are_said_and_the_board_zone_stands_at_the_top()
    {
        var (arrival, token, doctor) = await VisitAsync();
        foreach (var path in new[] { "assessments", "treatments", "mlc" })
        {
            Assert.Equal(HttpStatusCode.OK, (await doctor.GetAsync($"/api/v1/arrivals/{arrival}/{path}", activity: true)).StatusCode);
        }

        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            set session_replication_role = replica;
            update triage.triage set suggested_zone = 'red', override_reason_code = 'other', validation_flags = array['red_lowered_without_doctor', 'override_reason_missing'] where arrival_id = '{arrival}';
            update triage.arrival_state set current_zone = 'red' where arrival_id = '{arrival}';
            reset session_replication_role;
            """);
        var day = await env.ScalarAsync($"select token_day::text from registration.arrival where id = '{arrival}'");
        Assert.Equal(HttpStatusCode.NotFound, (await doctor.GetAsync($"/api/v1/timeline?day={day}&token=none")).StatusCode);
        var body = await OneAsync(doctor, arrival);
        Assert.Equal((token, "red"), (Text(body.GetProperty("visit"), "token"), Text(body.GetProperty("visit"), "zone")));
        Assert.All(body.GetProperty("events").EnumerateArray().Where(e => Text(e, "kind") is "triaged" or "retriaged"), e => Assert.Equal("reason", Text(e.GetProperty("facts"), "missing")));
        var opened = body.GetProperty("changes").EnumerateArray().Where(c => Text(c, "action") == "record.view").Select(c => Text(c, "entity")).ToHashSet();
        Assert.Contains("triage.mlc_event", opened);
        Assert.Equal(1L, await Sql.CountAsync(env.Database.Superuser, $"audit.audit_log where action = 'timeline.search' and entity_id = '{day} none'"));
    }

    [Fact]
    public async Task A_changed_audit_row_is_marked()
    {
        var (arrival, _, doctor) = await VisitAsync();
        await Sql.ExecuteAsync(env.Database.Superuser, $"""
            set session_replication_role = replica;
            update audit.audit_log set role = 'Doctor' where entity = 'registration.arrival' and entity_id = '{arrival}' and action = 'insert';
            reset session_replication_role;
            """);
        var broken = Assert.Single((await OneAsync(doctor, arrival)).GetProperty("changes").EnumerateArray(), c => !c.GetProperty("intact").GetBoolean());
        Assert.Equal(("registration.arrival", "insert"), (Text(broken, "entity"), Text(broken, "action")));
    }

    [Fact]
    public async Task The_database_function_keeps_to_the_site_and_the_log_itself_stays_closed()
    {
        var (arrival, _, _) = await VisitAsync();
        async Task<long> RowsAsync(string scope, Guid? site)
        {
            await using var connection = new NpgsqlConnection(env.Database.App);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand($"""
                select set_config('app.scope', '{scope}', true), set_config('app.site_id', '{site}', true);
                select count(*) from audit.entity_rows(array['registration.arrival'], array['{arrival}'], 10)
                """, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            await reader.NextResultAsync(TestContext.Current.CancellationToken);
            await reader.ReadAsync(TestContext.Current.CancellationToken);
            return reader.GetInt64(0);
        }

        Assert.True(await RowsAsync("site", SessionEnvironment.Site1) > 0);
        Assert.True(await RowsAsync("all", null) > 0);
        Assert.Equal(0, await RowsAsync("site", SessionEnvironment.Site2));
        Assert.Equal(0, await RowsAsync("site", null));
        Assert.Equal(0, await RowsAsync("", null));
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ScalarAsync<object>(env.Database.App, "select count(*) from audit.audit_log"));
    }

    /// <summary>A visit whose first triage reached the server after the re-triage, and which a doctor then took up.</summary>
    private async Task<(Guid Arrival, string Token, Browser Doctor)> VisitAsync()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (arrival, token) = await TriageTests.RegisterAsync(desk);
        var now = env.Clock.Now;
        foreach (var (browser, path, body) in new (Browser, string, object)[]
        {
            (nurse, "triages", TriageTests.Triage(now.AddMinutes(-5), "green", "green")),
            (nurse, "triages", TriageTests.Triage(now.AddMinutes(-20), "green", "yellow", TriageTests.Inputs(i => i["heartRate"] = 125), overrideReason: "Looks unwell")),
            (doctor, "mlc", new { action = "raised", at = now }),
        })
        {
            Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(browser, $"/api/v1/arrivals/{arrival}/{path}", body)).StatusCode);
        }

        return (arrival, token, doctor);
    }

    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.True((await browser.SignInAsync(SessionEnvironment.UserName(staff))).IsSuccessStatusCode);
        return browser;
    }

    private static async Task<JsonElement> OneAsync(Browser browser, Guid arrival)
    {
        var response = await browser.GetAsync($"/api/v1/timeline/{arrival}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static string? Text(JsonElement of, string field) => of.GetProperty(field).GetString();
}
