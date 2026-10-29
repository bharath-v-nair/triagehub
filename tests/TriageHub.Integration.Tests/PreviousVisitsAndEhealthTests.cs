using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.Modules.Integration.Contracts;

namespace TriageHub.Integration.Tests;

/// <summary>Arrivals, staff and patients for the step 1.6c part 2 tests; every call makes its own.</summary>
internal sealed class VisitScenario(SessionEnvironment env)
{
    public async Task<(Browser Browser, Guid StaffId)> StaffAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    public static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object? body = null, string? ifMatch = null) =>
        browser.SendAsync(HttpMethod.Post, path, body, activity: true, tweak: r =>
        {
            if (ifMatch is not null)
            {
                r.Headers.Add("If-Match", ifMatch);
            }
        });

    public static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        var response = await browser.SendAsync(HttpMethod.Get, path, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    public static string UniqueUhid() => $"SYN-V-{Guid.NewGuid():N}"[..18];

    /// <summary>Registers an arrival (<paramref name="registration"/> from <see cref="RegistrationTests.Register"/>) and has a nurse triage it Yellow with two vitals.</summary>
    public async Task<Guid> TriagedAsync(Guid site, object registration)
    {
        var (desk, _) = await StaffAsync("DEO", site);
        var (nurse, _) = await StaffAsync("Nurse", site, "tablet");
        var registered = await PostAsync(desk, "/api/v1/arrivals", registration);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var arrival = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();
        var triage = new
        {
            performedAt = env.Clock.Now,
            ruleVersionId = TriageTests.RuleV1,
            inputs = new { temperatureC = 37.4, heartRate = 112 },
            suggestedZone = "incomplete",
            firedRules = Array.Empty<string>(),
            confirmedZone = "yellow",
            overrideReason = "Looks unwell",
        };
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", triage)).StatusCode);
        return arrival;
    }

    /// <summary>A doctor's assessment with this diagnosis, one treatment entry and a disposition.</summary>
    public async Task CloseAsync(Browser doctor, Guid doctorId, Guid arrival, string diagnosis, string kind = "discharged")
    {
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "medical", findings = new { rs = new { text = "Wheeze" } }, provisionalDiagnosis = diagnosis })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments",
            new { what = "Salbutamol nebulisation", doseRoute = "5 mg neb", givenAt = env.Clock.Now, givenBy = doctorId })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind })).StatusCode);
    }

    public async Task DrainOutboxAsync(ApiFactory? api = null)
    {
        var dispatcher = (api ?? env.Api).Services.GetRequiredService<TriageHub.BuildingBlocks.Platform.OutboxDispatcher>();
        while (await dispatcher.DispatchBatchAsync(CancellationToken.None) > 0)
        {
        }
    }

    public Task<int> SendSummariesAsync(ApiFactory? api = null) =>
        (api ?? env.Api).Services.GetRequiredService<IEhealthSummarySender>().SendDueAsync(CancellationToken.None);
}

/// <summary>
/// Step 1.6c part 2 (ADR 0017, LLD §4.8, §4.9): the same patient's previous ED visits at this site, and the FHIR-shaped
/// visit summary sent to the fake eHealth adapter after a disposition.
/// </summary>
public sealed class PreviousVisitsAndEhealthTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private readonly VisitScenario _visits = new(env);

    private Task<string> ScalarAsync(string sql) => env.ScalarAsync(sql);

    [Fact]
    public async Task Previous_visits_are_the_same_patients_earlier_closed_visits_at_this_site_and_the_lookup_is_audited_without_the_uhid()
    {
        var uhid = VisitScenario.UniqueUhid();
        var patient = Guid.CreateVersion7();
        var (doctor, doctorId) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var (otherDoctor, otherDoctorId) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site2);

        var earlier = await _visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(newPatient: RegistrationTests.Known(uhid: uhid), patientId: patient, more: new { arrivedAt = env.Clock.Now.AddDays(-2) }));
        await _visits.CloseAsync(doctor, doctorId, earlier, "Asthma");
        var amended = (await VisitScenario.GetAsync(doctor, $"/api/v1/arrivals/{earlier}/assessments")).GetProperty("items")[0].GetProperty("assessmentId").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{earlier}/assessments",
            new { performedAt = env.Clock.Now, kind = "medical", findings = new { }, provisionalDiagnosis = "Acute severe asthma", supersedesId = amended, amendReason = "Peak flow" })).StatusCode);
        var stillOpen = await _visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(patientId: patient, more: new { arrivedAt = env.Clock.Now.AddDays(-1) }));
        var elsewhere = await _visits.TriagedAsync(SessionEnvironment.Site2,
            RegistrationTests.Register(patientId: patient, more: new { arrivedAt = env.Clock.Now.AddDays(-3), exactLookup = new { uhid } }));
        await _visits.CloseAsync(otherDoctor, otherDoctorId, elsewhere, "Fracture");
        var current = await _visits.TriagedAsync(SessionEnvironment.Site1, RegistrationTests.Register(patientId: patient));

        var visits = await VisitScenario.GetAsync(doctor, $"/api/v1/arrivals/{current}/previous-visits");

        var item = Assert.Single(visits.GetProperty("items").EnumerateArray());
        Assert.Equal(earlier, item.GetProperty("arrivalId").GetGuid());
        Assert.Equal("yellow|Acute severe asthma|discharged", $"{item.GetProperty("zone")}|{item.GetProperty("provisionalDiagnosis")}|{item.GetProperty("disposition")}");
        Assert.Equal("Salbutamol nebulisation", Assert.Single(item.GetProperty("treatments").EnumerateArray()).GetProperty("what").GetString());
        Assert.Contains(uhid, visits.GetProperty("ehealthLink").GetString());
        Assert.NotEqual(stillOpen, item.GetProperty("arrivalId").GetGuid());
        Assert.Equal("1", await ScalarAsync(
            $"select count(*) from audit.audit_log where action = 'record.view' and entity = 'triage.previous_visit' and entity_id = '{current}' and after->>'rows' = '1' and after->'arrivals'->>0 = '{earlier}'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from audit.audit_log where coalesce(before::text, '') || coalesce(after::text, '') like '%{uhid}%'"));
        Assert.DoesNotContain(env.Logs.Lines, line => line.Contains(uhid, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_disposition_sends_a_fhir_shaped_summary_with_only_the_allowed_fields_and_doctors_can_read_it()
    {
        var uhid = VisitScenario.UniqueUhid();
        var name = $"Synth{Guid.NewGuid():N}"[..14];
        var (doctor, doctorId) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var (desk, _) = await _visits.StaffAsync("DEO", SessionEnvironment.Site1);
        var arrival = await _visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(newPatient: RegistrationTests.Known(name: name, phone: "00000 67890", uhid: uhid), patientId: Guid.CreateVersion7()));
        await _visits.CloseAsync(doctor, doctorId, arrival, "Bronchial asthma", "admitted_ward");

        await _visits.DrainOutboxAsync();
        Assert.Equal("queued|0", await ScalarAsync($"select status || '|' || attempts from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
        Assert.True(await _visits.SendSummariesAsync() >= 1);

        Assert.Equal("sent|1|true", await ScalarAsync(
            $"select status || '|' || attempts || '|' || (adapter_ref like 'fake-%' and sent_at is not null) from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
        Assert.Equal("1", await ScalarAsync($"select count(*) from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
        var summary = await VisitScenario.GetAsync(doctor, $"/api/v1/arrivals/{arrival}/ehealth-summary");
        Assert.Equal("sent", summary.GetProperty("status").GetString());
        var bundle = summary.GetProperty("fhirBundle");
        Assert.Equal("Bundle", bundle.GetProperty("resourceType").GetString());
        var resources = bundle.GetProperty("entry").EnumerateArray().Select(e => e.GetProperty("resource")).ToList();
        Assert.Equal(["Condition", "Encounter", "Observation"], resources.Select(r => r.GetProperty("resourceType").GetString()!).Distinct().Order());
        var encounter = resources.Single(r => r.GetProperty("resourceType").GetString() == "Encounter");
        Assert.Equal(uhid, encounter.GetProperty("subject").GetProperty("identifier").GetProperty("value").GetString());
        Assert.Equal("admitted_ward", encounter.GetProperty("hospitalization").GetProperty("dischargeDisposition").GetProperty("coding")[0].GetProperty("code").GetString());
        Assert.Equal("Bronchial asthma", resources.Single(r => r.GetProperty("resourceType").GetString() == "Condition").GetProperty("code").GetProperty("text").GetString());
        var observations = resources.Where(r => r.GetProperty("resourceType").GetString() == "Observation").ToList();
        Assert.Contains(observations, r => r.GetProperty("code").TryGetProperty("coding", out var coding) && coding[0].GetProperty("code").GetString() == "8867-4"
            && r.GetProperty("valueQuantity").GetProperty("value").GetDecimal() == 112);
        Assert.Contains(observations, r => r.TryGetProperty("valueCodeableConcept", out var zone) && zone.GetProperty("coding")[0].GetProperty("code").GetString() == "yellow");
        var text = bundle.GetRawText();
        Assert.DoesNotContain(name, text);
        Assert.DoesNotContain("67890", text);
        Assert.DoesNotContain("Salbutamol", text);
        Assert.DoesNotContain("Wheeze", text);
        Assert.Equal("1", await ScalarAsync($"select count(*) from audit.audit_log where action = 'record.view' and entity = 'integration.ehealth_visit_summary' and entity_id = '{arrival}'"));
        Assert.Equal("0", await ScalarAsync($"select count(*) from audit.audit_log where coalesce(before::text, '') || coalesce(after::text, '') like '%{uhid}%'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}/ehealth-summary", activity: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/ehealth-summary")).StatusCode);
    }

    [Fact]
    public async Task A_summary_waits_for_a_uhid_and_is_sent_once_the_unknown_patient_is_linked()
    {
        var (doctor, doctorId) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var (desk, _) = await _visits.StaffAsync("DEO", SessionEnvironment.Site1);
        var arrival = await _visits.TriagedAsync(SessionEnvironment.Site1, RegistrationTests.Register(
            newPatient: new { sex = "male", ageEstimateYears = 40, identifyingMarks = "Scar on left forearm" },
            more: new { isUnknown = true, phoneSkipReason = "unconscious", addressSkipReason = "unconscious" }));
        await _visits.CloseAsync(doctor, doctorId, arrival, "Head injury", "admitted_icu");
        await _visits.DrainOutboxAsync();
        await _visits.SendSummariesAsync();
        Assert.Equal("uhid_pending|0", await ScalarAsync($"select status || '|' || attempts from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
        Assert.Equal(JsonValueKind.Null, (await VisitScenario.GetAsync(doctor, $"/api/v1/arrivals/{arrival}/previous-visits")).GetProperty("ehealthLink").ValueKind);

        var uhid = VisitScenario.UniqueUhid();
        var version = await ScalarAsync($"select version from registration.arrival where id = '{arrival}'");
        Assert.Equal(HttpStatusCode.OK, (await VisitScenario.PostAsync(desk, $"/api/v1/arrivals/{arrival}/link-patient",
            new { newPatient = RegistrationTests.Known(uhid: uhid), reason = "Relative identified him" }, $"\"{version}\"")).StatusCode);
        await _visits.DrainOutboxAsync();
        Assert.Equal("queued", await ScalarAsync($"select status from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
        await _visits.SendSummariesAsync();

        Assert.Equal($"sent|{uhid}", await ScalarAsync(
            $"select status || '|' || (payload->'entry'->0->'resource'->'subject'->'identifier'->>'value') from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task Another_sites_doctor_gets_404_on_every_new_endpoint_and_changes_nothing()
    {
        var (doctor, doctorId) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var (other, _) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site2);
        var arrival = await _visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(newPatient: RegistrationTests.Known(uhid: VisitScenario.UniqueUhid()), patientId: Guid.CreateVersion7()));
        await _visits.CloseAsync(doctor, doctorId, arrival, "Gastritis");
        await _visits.DrainOutboxAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}/previous-visits", activity: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}/ehealth-summary", activity: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await VisitScenario.PostAsync(other, $"/api/v1/arrivals/{arrival}/ehealth-summary")).StatusCode);
        Assert.Equal("queued|0", await ScalarAsync($"select status || '|' || attempts from integration.ehealth_visit_summary where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_treatment_given_by_someone_not_on_the_sites_staff_and_a_reason_without_supersedes_are_flagged_and_kept()
    {
        var (doctor, _) = await _visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var nurse = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var elsewhere = await env.NewStaffAsync("Nurse", SessionEnvironment.Site2);
        var arrival = await _visits.TriagedAsync(SessionEnvironment.Site1, RegistrationTests.Register());

        async Task<string> FlagsAsync(Guid givenBy)
        {
            var response = await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments", new { what = "IV fluids", givenAt = env.Clock.Now, givenBy });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var id = (await Browser.JsonAsync(response)).GetProperty("entryId").GetGuid();
            return await ScalarAsync($"select ('given_by_unknown' = any (validation_flags))::text || '|' || given_by from triage.treatment_entry where id = '{id}'");
        }

        Assert.Equal($"false|{nurse}", await FlagsAsync(nurse));
        Assert.Equal($"true|{elsewhere}", await FlagsAsync(elsewhere));
        var stranger = Guid.CreateVersion7();
        Assert.Equal($"true|{stranger}", await FlagsAsync(stranger));

        var assessed = await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "trauma", findings = new { a = new { nad = true } }, amendReason = "Corrected the airway note" });
        Assert.Equal(HttpStatusCode.Created, assessed.StatusCode);
        var assessment = (await Browser.JsonAsync(assessed)).GetProperty("assessmentId").GetGuid();
        Assert.Equal("true|Corrected the airway note", await ScalarAsync(
            $"select ('supersedes_missing' = any (validation_flags))::text || '|' || amend_reason from triage.doctor_assessment where id = '{assessment}'"));
    }
}

/// <summary>
/// A failed send to eHealth is retried with backoff and never dropped (LLD §4.9). Own class, so its own database: the
/// failing adapter it switches on would otherwise fail other tests' queued summaries.
/// </summary>
public sealed class EhealthSummaryRetryTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    [Fact]
    public async Task A_failed_send_is_retried_with_backoff_kept_as_failed_after_ten_attempts_and_requeued_by_a_doctor()
    {
        var visits = new VisitScenario(env);
        var (doctor, doctorId) = await visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var arrival = await visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(newPatient: RegistrationTests.Known(uhid: VisitScenario.UniqueUhid()), patientId: Guid.CreateVersion7()));
        await visits.CloseAsync(doctor, doctorId, arrival, "Syncope");
        await visits.DrainOutboxAsync();
        var row = $"from integration.ehealth_visit_summary where arrival_id = '{arrival}'";

        var outage = new TestClock { Now = env.Clock.Now };
        await using var down = env.Create(new() { ["Ehealth:FakeFail"] = "true" }, clock: outage);
        await visits.SendSummariesAsync(down);
        Assert.Equal("queued|1|true|true", await env.ScalarAsync(
            $"select status || '|' || attempts || '|' || (next_attempt_at > '{outage.Now:O}') || '|' || (last_error is not null) {row}"));
        await visits.SendSummariesAsync(down);
        Assert.Equal("1", await env.ScalarAsync($"select attempts {row}"));

        for (var attempt = 2; attempt <= 10; attempt++)
        {
            outage.Now = outage.Now.AddMinutes(10);
            await visits.SendSummariesAsync(down);
        }

        Assert.Equal("failed|10", await env.ScalarAsync($"select status || '|' || attempts {row}"));
        outage.Now = outage.Now.AddHours(1);
        await visits.SendSummariesAsync(down);
        Assert.Equal("failed|10", await env.ScalarAsync($"select status || '|' || attempts {row}"));
        Assert.Equal("False", await env.ScalarAsync("select has_table_privilege('triagehub_system', 'integration.ehealth_visit_summary', 'delete')"));
        Assert.Equal("False", await env.ScalarAsync("select has_table_privilege('triagehub_app', 'integration.ehealth_visit_summary', 'delete')"));
        Assert.Equal("failed", (await VisitScenario.GetAsync(doctor, $"/api/v1/arrivals/{arrival}/ehealth-summary")).GetProperty("status").GetString());

        var requeued = await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/ehealth-summary");
        Assert.Equal(HttpStatusCode.Accepted, requeued.StatusCode);
        var body = await Browser.JsonAsync(requeued);
        Assert.Equal("queued|0", $"{body.GetProperty("status")}|{body.GetProperty("attempts")}");
        Assert.Equal(HttpStatusCode.Conflict, (await VisitScenario.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/ehealth-summary")).StatusCode);
        await visits.SendSummariesAsync();
        Assert.Equal("sent|1", await env.ScalarAsync($"select status || '|' || attempts {row}"));
    }
}
