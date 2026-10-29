using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step 1.6c (ADR 0017, LLD §4.8): the doctor's assessment, treatment entries and the MLC flag. Clinical notes are
/// medico-legal records: append-only, a correction is a new row with a reason that points at the original, every write
/// records its author (<c>ICommandAuthor</c>) and is audited, and nothing here changes a triage zone. Every test makes its
/// own arrivals and staff.
/// </summary>
public sealed class DoctorWorkspaceTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly object Trauma = new { a = new { nad = true }, b = new { text = "Air entry reduced on the left", nad = false }, c = new { nad = true } };

    private async Task<(Browser Browser, Guid StaffId)> StaffAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    /// <summary>A registered arrival triaged Yellow by a nurse of the site.</summary>
    private async Task<Guid> TriagedArrivalAsync(Guid site, object? registration = null)
    {
        var (desk, _) = await StaffAsync("DEO", site);
        var (nurse, _) = await StaffAsync("Nurse", site, "tablet");
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(more: registration), activity: true);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var arrival = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();
        var triage = new
        {
            performedAt = env.Clock.Now,
            ruleVersionId = TriageTests.RuleV1,
            inputs = new { temperatureC = 37.0 },
            suggestedZone = "incomplete",
            firedRules = Array.Empty<string>(),
            confirmedZone = "yellow",
            overrideReason = "Looks unwell",
        };
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", triage)).StatusCode);
        return arrival;
    }

    private static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object body) => browser.SendAsync(HttpMethod.Post, path, body, activity: true);

    private static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        var response = await browser.SendAsync(HttpMethod.Get, path, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response, string idProperty)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Browser.JsonAsync(response)).GetProperty(idProperty).GetGuid();
    }

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    private async Task DrainOutboxAsync()
    {
        var dispatcher = env.Api.Services.GetRequiredService<TriageHub.BuildingBlocks.Platform.OutboxDispatcher>();
        while (await dispatcher.DispatchBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    [Fact]
    public async Task A_doctors_assessment_is_stored_with_its_author_audited_and_never_changes_the_zone()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, doctorId) = await StaffAsync("Doctor", SessionEnvironment.Site1);

        var id = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma, provisionalDiagnosis = "Left haemothorax" }), "assessmentId");

        Assert.Equal($"{doctorId}|trauma", await ScalarAsync($"select doctor_id || '|' || kind from triage.doctor_assessment where id = '{id}'"));
        Assert.Equal("true", await ScalarAsync($"select findings->'a'->>'nad' from triage.doctor_assessment where id = '{id}'"));
        Assert.Equal("1", await ScalarAsync(
            $"select count(*) from audit.audit_log where entity = 'triage.doctor_assessment' and entity_id = '{id}' and action = 'insert' and actor_id = '{doctorId}'"));
        Assert.Equal("[identifying]", await ScalarAsync(
            $"select after->>'provisional_diagnosis' from audit.audit_log where entity = 'triage.doctor_assessment' and entity_id = '{id}'"));
        Assert.Equal("yellow|true", await ScalarAsync($"select current_zone || '|' || (first_doctor_at is not null) from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from platform.outbox where type = 'AssessmentRecorded' and entity_id = '{arrival}'"));

        var list = await GetAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments");
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal("Left haemothorax", item.GetProperty("provisionalDiagnosis").GetString());
        Assert.Equal("Air entry reduced on the left", item.GetProperty("findings").GetProperty("b").GetProperty("text").GetString());
        Assert.False(item.GetProperty("superseded").GetBoolean());
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where action = 'record.view' and entity = 'triage.doctor_assessment' and entity_id = '{arrival}'"));
    }

    [Fact]
    public async Task An_amended_assessment_keeps_the_original_and_a_missing_reason_is_flagged_not_rejected()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, _) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var original = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now.AddMinutes(-3), kind = "medical", findings = new { rs = new { nad = true }, cvs = new { text = "Murmur" } }, provisionalDiagnosis = "Pneumonia" }), "assessmentId");

        var amended = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now.AddMinutes(-2), kind = "medical", findings = new { rs = new { text = "Crepitations right base" } }, provisionalDiagnosis = "Right lower lobe pneumonia", supersedesId = original, amendReason = "Re-examined" }), "assessmentId");
        var noReason = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now.AddMinutes(-1), kind = "medical", findings = new { }, supersedesId = amended }), "assessmentId");

        Assert.Equal("Pneumonia", await ScalarAsync($"select provisional_diagnosis from triage.doctor_assessment where id = '{original}'"));
        Assert.Equal($"{original}|Re-examined", await ScalarAsync($"select supersedes_id || '|' || amend_reason from triage.doctor_assessment where id = '{amended}'"));
        Assert.Equal("True", await ScalarAsync($"select 'amend_reason_missing' = any (validation_flags) from triage.doctor_assessment where id = '{noReason}'"));

        var items = (await GetAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([noReason, amended, original], items.Select(i => i.GetProperty("assessmentId").GetGuid()));
        Assert.Equal([false, true, true], items.Select(i => i.GetProperty("superseded").GetBoolean()));
    }

    [Fact]
    public async Task Only_a_doctor_writes_an_assessment_and_a_malformed_one_is_rejected()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (nurse, _) = await StaffAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var (doctor, _) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var path = $"/api/v1/arrivals/{arrival}/assessments";

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(nurse, path, new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, path, new { performedAt = env.Clock.Now, kind = "surgical", findings = Trauma })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, path, new { performedAt = env.Clock.Now, kind = "medical", findings = Trauma })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, path, new { performedAt = env.Clock.Now, kind = "trauma", findings = new { a = "fine" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, path, new { kind = "trauma", findings = Trauma })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(doctor, $"/api/v1/arrivals/{Guid.CreateVersion7()}/assessments", new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma })).StatusCode);
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.doctor_assessment where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_treatment_amendment_keeps_the_original_and_both_are_listed()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, doctorId) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var nurseId = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var given = env.Clock.Now.AddMinutes(-5);
        var entry = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments",
            new { what = "Paracetamol", doseRoute = "650 mg oral", givenAt = given, givenBy = nurseId }), "entryId");

        var amendment = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments/{entry}/amendments",
            new { what = "Paracetamol", doseRoute = "500 mg oral", givenAt = given, givenBy = nurseId, reason = "Dose written wrongly" }), "entryId");
        var noReason = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments/{amendment}/amendments",
            new { what = "Paracetamol", doseRoute = "500 mg oral", givenAt = given, givenBy = nurseId }), "entryId");

        Assert.Equal("650 mg oral", await ScalarAsync($"select dose_route from triage.treatment_entry where id = '{entry}'"));
        Assert.Equal($"{entry}|Dose written wrongly|{doctorId}", await ScalarAsync($"select amends_id || '|' || amend_reason || '|' || recorded_by from triage.treatment_entry where id = '{amendment}'"));
        Assert.Equal("True", await ScalarAsync($"select 'amend_reason_missing' = any (validation_flags) from triage.treatment_entry where id = '{noReason}'"));
        Assert.Equal("3", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.treatment_entry' and action = 'insert' and entity_id in ('{entry}', '{amendment}', '{noReason}')"));
        Assert.Equal("yellow", await ScalarAsync($"select current_zone from triage.arrival_state where arrival_id = '{arrival}'"));

        var items = (await GetAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments")).GetProperty("items").EnumerateArray().ToList();
        var original = Assert.Single(items, i => i.GetProperty("entryId").GetGuid() == entry);
        Assert.Equal("650 mg oral", original.GetProperty("doseRoute").GetString());
        Assert.Equal([amendment], original.GetProperty("amendedBy").EnumerateArray().Select(a => a.GetGuid()));
        Assert.Equal(3, items.Count);
    }

    [Fact]
    public async Task Only_a_doctor_records_treatment_and_an_unknown_entry_cannot_be_amended()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (nurse, nurseId) = await StaffAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var (doctor, _) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var body = new { what = "Oxygen", doseRoute = "4 L/min mask", givenAt = env.Clock.Now, givenBy = nurseId };

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/treatments", body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments", new { what = " ", givenAt = env.Clock.Now, givenBy = nurseId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments", new { what = "Oxygen", givenBy = nurseId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments/{Guid.CreateVersion7()}/amendments", new { body.what, body.givenAt, body.givenBy, reason = "x" })).StatusCode);

        // An entry of another arrival cannot be amended through this one.
        var other = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var otherEntry = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{other}/treatments", body), "entryId");
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments/{otherEntry}/amendments", new { body.what, body.givenAt, body.givenBy, reason = "x" })).StatusCode);
        Assert.Equal("0", await ScalarAsync($"select count(*) from triage.treatment_entry where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Clinical_notes_are_append_only_for_the_runtime_roles()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, _) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments", new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma });
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments", new { what = "Oxygen", givenAt = env.Clock.Now, givenBy = Guid.CreateVersion7() });
        await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/mlc", new { action = "raised", at = env.Clock.Now });

        foreach (var role in new[] { env.Database.App, env.Database.System })
        {
            foreach (var table in new[] { "doctor_assessment", "treatment_entry", "mlc_event" })
            {
                foreach (var sql in new[] { $"update triage.{table} set site_id = site_id where arrival_id = '{arrival}'", $"delete from triage.{table} where arrival_id = '{arrival}'" })
                {
                    var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ScalarAsync<object>(role, sql, Sql.SiteScope(SessionEnvironment.Site1)));
                    Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
                }
            }
        }

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await doctor.SendAsync(HttpMethod.Put, $"/api/v1/arrivals/{arrival}/assessments", new { }, activity: true)).StatusCode);
    }

    [Fact]
    public async Task Possible_mlc_from_the_desk_is_confirmed_only_by_a_doctor_and_cleared_only_with_a_reason()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1, new { possibleMlc = true });
        await DrainOutboxAsync();
        Assert.Equal("possible", await ScalarAsync($"select mlc_status from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.mlc_event where arrival_id = '{arrival}' and action = 'raised'"));

        Assert.Equal("DEO", await ScalarAsync($"select role from triage.mlc_event where arrival_id = '{arrival}'"));
        await DrainOutboxAsync();
        Assert.Equal("1", await ScalarAsync($"select count(*) from triage.mlc_event where arrival_id = '{arrival}'"));

        var (nurse, _) = await StaffAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var (doctor, doctorId) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var path = $"/api/v1/arrivals/{arrival}/mlc";
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(nurse, path, new { action = "confirmed", at = env.Clock.Now })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(nurse, path, new { action = "cleared", at = env.Clock.Now, note = "Not MLC" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(doctor, path, new { action = "deleted", at = env.Clock.Now })).StatusCode);

        var confirmed = await Browser.JsonAsync(await PostAsync(doctor, path, new { action = "confirmed", at = env.Clock.Now }));
        Assert.Equal("confirmed", confirmed.GetProperty("status").GetString());

        // A later raise or a clear without a reason never makes it less of an MLC (fail safe); both are stored.
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, path, new { action = "raised", at = env.Clock.Now })).StatusCode);
        var unexplained = await Browser.JsonAsync(await PostAsync(doctor, path, new { action = "cleared", at = env.Clock.Now }));
        Assert.Equal("confirmed", unexplained.GetProperty("status").GetString());
        Assert.Equal("confirmed", await ScalarAsync($"select mlc_status from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal("True", await ScalarAsync($"select 'reason_missing' = any (validation_flags) from triage.mlc_event where id = '{unexplained.GetProperty("mlcEventId").GetGuid()}'"));

        var cleared = await Browser.JsonAsync(await PostAsync(doctor, path, new { action = "cleared", at = env.Clock.Now, note = "Domestic fall, no foul play" }));
        Assert.Equal("cleared", cleared.GetProperty("status").GetString());
        Assert.Equal("cleared|yellow", await ScalarAsync($"select mlc_status || '|' || current_zone from triage.arrival_state where arrival_id = '{arrival}'"));
        Assert.Equal($"{doctorId}|Doctor", await ScalarAsync($"select by_staff_id || '|' || role from triage.mlc_event where id = '{cleared.GetProperty("mlcEventId").GetGuid()}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where entity = 'triage.mlc_event' and entity_id = '{cleared.GetProperty("mlcEventId").GetGuid()}' and actor_id = '{doctorId}'"));
        Assert.Equal("5", await ScalarAsync($"select count(*) from triage.mlc_event where arrival_id = '{arrival}'"));
        Assert.Equal(5, (await GetAsync(doctor, path)).GetProperty("items").GetArrayLength());
        Assert.Equal("5", await ScalarAsync($"select count(*) from platform.outbox where type = 'MlcChanged' and entity_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_doctor_of_another_site_reaches_no_new_endpoint_and_writes_nothing()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, doctorId) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var entry = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments", new { what = "Oxygen", givenAt = env.Clock.Now, givenBy = doctorId }), "entryId");
        var (other, _) = await StaffAsync("Doctor", SessionEnvironment.Site2);

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, $"/api/v1/arrivals/{arrival}/assessments", new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, $"/api/v1/arrivals/{arrival}/treatments", new { what = "Oxygen", givenAt = env.Clock.Now, givenBy = doctorId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, $"/api/v1/arrivals/{arrival}/treatments/{entry}/amendments", new { what = "Oxygen", givenAt = env.Clock.Now, givenBy = doctorId, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, $"/api/v1/arrivals/{arrival}/mlc", new { action = "confirmed", at = env.Clock.Now })).StatusCode);
        foreach (var list in new[] { "assessments", "treatments", "mlc" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}/{list}", activity: true)).StatusCode);
        }

        Assert.Equal("0|1|0", await ScalarAsync($"""
            select (select count(*) from triage.doctor_assessment where arrival_id = '{arrival}') || '|' ||
                   (select count(*) from triage.treatment_entry where arrival_id = '{arrival}') || '|' ||
                   (select count(*) from triage.mlc_event where arrival_id = '{arrival}')
            """));
    }

    [Fact]
    public async Task The_desk_raises_mlc_and_only_clinical_staff_read_the_notes()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (desk, _) = await StaffAsync("DEO", SessionEnvironment.Site1);
        var (nurse, _) = await StaffAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var raised = await Browser.JsonAsync(await PostAsync(desk, $"/api/v1/arrivals/{arrival}/mlc", new { action = "raised", at = env.Clock.Now }));
        Assert.Equal("possible|DEO", raised.GetProperty("status").GetString() + "|" + raised.GetProperty("role").GetString());

        foreach (var list in new[] { "assessments", "treatments", "mlc" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await desk.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}/{list}", activity: true)).StatusCode);
            await GetAsync(nurse, $"/api/v1/arrivals/{arrival}/{list}");
        }
    }

    [Fact]
    public async Task An_assessment_superseding_another_arrivals_assessment_is_kept_and_flagged()
    {
        var arrival = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var other = await TriagedArrivalAsync(SessionEnvironment.Site1);
        var (doctor, _) = await StaffAsync("Doctor", SessionEnvironment.Site1);
        var foreign = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{other}/assessments", new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma }), "assessmentId");

        var id = await CreatedIdAsync(await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "trauma", findings = Trauma, supersedesId = foreign, amendReason = "Wrong patient" }), "assessmentId");

        Assert.Equal("True", await ScalarAsync($"select 'supersedes_unknown' = any (validation_flags) from triage.doctor_assessment where id = '{id}'"));
        var item = Assert.Single((await GetAsync(doctor, $"/api/v1/arrivals/{other}/assessments")).GetProperty("items").EnumerateArray());
        Assert.False(item.GetProperty("superseded").GetBoolean());
    }
}
