using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// <c>GET /arrivals/{id}</c>, the full patient view (LLD §4.8, ADR 0017): arrival, patient, every triage in clinical-time
/// order, the doctor's notes, MLC and disposition; the arrival version as ETag; nurses and doctors of the site only (another
/// site's arrival is 404); one record-view audit row per read. Every test makes its own arrivals and staff.
/// </summary>
public sealed class ArrivalDetailTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        var staff = await env.NewStaffAsync(role, site);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return browser;
    }

    private static Task<HttpResponseMessage> GetAsync(Browser browser, Guid arrival) => browser.SendAsync(HttpMethod.Get, $"/api/v1/arrivals/{arrival}", activity: true);

    private static async Task<JsonElement> DetailAsync(Browser browser, Guid arrival)
    {
        var response = await GetAsync(browser, arrival);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        Assert.Equal($"\"{body.GetProperty("version").GetInt32()}\"", response.Headers.ETag?.Tag);
        return body;
    }

    private static async Task Expect(Task<HttpResponseMessage> request, HttpStatusCode status) => Assert.Equal(status, (await request).StatusCode);

    [Fact]
    public async Task The_patient_view_has_the_arrival_patient_every_triage_in_clinical_order_and_the_doctors_notes()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (arrival, token) = await TriageTests.RegisterAsync(desk);
        var now = env.Clock.Now;
        // The re-triage reaches the server first; the earlier triage syncs late and must still come first in the history.
        await Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(now.AddMinutes(-5), "green", "green")), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            TriageTests.Triage(now.AddMinutes(-20), "green", "yellow", TriageTests.Inputs(i => i["heartRate"] = 125), overrideReason: "Looks unwell")), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = now, kind = "medical", findings = new { rs = new { nad = true } }, provisionalDiagnosis = "Viral fever" }), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments",
            new { what = "Paracetamol", doseRoute = "650 mg oral", givenAt = now, givenBy = Guid.CreateVersion7() }), HttpStatusCode.Created);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/mlc", new { action = "raised", at = now }), HttpStatusCode.Created);

        var detail = await DetailAsync(doctor, arrival);

        Assert.Equal(arrival, detail.GetProperty("arrivalId").GetGuid());
        Assert.Equal(token, detail.GetProperty("token").GetString());
        Assert.Equal("green", detail.GetProperty("currentZone").GetString());
        Assert.Equal("waiting", detail.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, detail.GetProperty("nextRetriageDueAt").ValueKind);
        // Each triage keeps its own due time (study outcome "re-triage on time"); the newest one's is the patient's.
        Assert.Equal("2|t", await env.ScalarAsync($"""
            select count(t.retriage_due_at) || '|' || case when max(t.retriage_due_at) = min(s.next_retriage_due_at) then 't' else 'f' end
              from triage.triage t join triage.arrival_state s on s.arrival_id = t.arrival_id where t.arrival_id = '{arrival}'
            """));
        Assert.Equal(JsonValueKind.String, detail.GetProperty("firstDoctorAt").ValueKind);
        var patient = detail.GetProperty("patient");
        Assert.Equal(detail.GetProperty("patientId").GetGuid(), patient.GetProperty("patientId").GetGuid());
        Assert.Equal(detail.GetProperty("patientLabel").GetString(), patient.GetProperty("name").GetString());
        Assert.Equal("female", patient.GetProperty("sex").GetString());
        Assert.Equal(42, patient.GetProperty("ageYears").GetInt32());
        Assert.Equal(JsonValueKind.Null, patient.GetProperty("uhid").ValueKind);

        var triages = detail.GetProperty("triages").EnumerateArray().ToList();
        Assert.Equal(["yellow", "green"], triages.Select(t => t.GetProperty("confirmedZone").GetString()));
        Assert.Equal([2, 1], triages.Select(t => t.GetProperty("seq").GetInt32()));
        Assert.Equal(125, triages[0].GetProperty("inputs").GetProperty("heartRate").GetInt32());
        Assert.True(triages[0].TryGetProperty("serverZone", out _));
        Assert.Equal(arrival, triages[0].GetProperty("arrivalId").GetGuid());

        var flags = detail.GetProperty("flags");
        Assert.False(flags.GetProperty("unknownPatient").GetBoolean());
        Assert.True(flags.GetProperty("uhidPending").GetBoolean());
        Assert.Equal("possible", flags.GetProperty("mlc").GetString());
        Assert.Equal("Viral fever", Assert.Single(detail.GetProperty("assessments").EnumerateArray()).GetProperty("provisionalDiagnosis").GetString());
        Assert.Equal("Paracetamol", Assert.Single(detail.GetProperty("treatments").EnumerateArray()).GetProperty("what").GetString());
        Assert.Equal("raised", Assert.Single(detail.GetProperty("mlcEvents").EnumerateArray()).GetProperty("action").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("disposition").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("ehealthLink").ValueKind);

        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from audit.audit_log where action = 'record.view' and entity = 'registration.arrival' and entity_id = '{arrival}' and after->>'rows' = '2'"));
        await DetailAsync(doctor, arrival);
        Assert.Equal("2", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'record.view' and entity = 'registration.arrival' and entity_id = '{arrival}'"));
    }

    [Fact]
    public async Task An_untriaged_unknown_patient_shows_no_zone_not_a_low_one()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals", RegistrationTests.Register(newPatient: new { sex = "male", ageEstimateYears = 40 },
            more: new { isUnknown = true, phoneSkipReason = "unconscious", addressSkipReason = "unconscious" }), activity: true);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var arrival = (await Browser.JsonAsync(registered)).GetProperty("arrivalId").GetGuid();

        var detail = await DetailAsync(await SignedInAsync("Nurse", SessionEnvironment.Site1), arrival);

        Assert.Equal(JsonValueKind.Null, detail.GetProperty("currentZone").ValueKind);
        Assert.Equal("waiting", detail.GetProperty("status").GetString());
        Assert.Empty(detail.GetProperty("triages").EnumerateArray());
        Assert.Equal("Unknown male ~40", detail.GetProperty("patientLabel").GetString());
        Assert.True(detail.GetProperty("flags").GetProperty("unknownPatient").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("firstDoctorAt").ValueKind);
    }

    [Fact]
    public async Task A_disposition_then_left_ed_closes_the_view_and_each_bumps_the_etag()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var before = (await DetailAsync(doctor, arrival)).GetProperty("version").GetInt32();

        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/disposition", new { kind = "discharged" }), HttpStatusCode.Created);

        var decided = await DetailAsync(doctor, arrival);
        await Expect(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/left-ed", new { }), HttpStatusCode.Created);
        var detail = await DetailAsync(doctor, arrival);

        Assert.Equal("discharged", detail.GetProperty("disposition").GetString());
        Assert.Equal("decided", decided.GetProperty("status").GetString());
        Assert.Equal("closed", detail.GetProperty("status").GetString());
        Assert.True(decided.GetProperty("version").GetInt32() > before);
        Assert.True(detail.GetProperty("version").GetInt32() > decided.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Another_sites_arrival_is_404_and_only_nurses_and_doctors_read_it()
    {
        var (arrival, _) = await TriageTests.RegisterAsync(await SignedInAsync("DEO", SessionEnvironment.Site1));

        await Expect(GetAsync(await SignedInAsync("Doctor", SessionEnvironment.Site2), arrival), HttpStatusCode.NotFound);
        await Expect(GetAsync(await SignedInAsync("Doctor", SessionEnvironment.Site1), Guid.CreateVersion7()), HttpStatusCode.NotFound);
        foreach (var role in new[] { "DEO", "HospitalManager" })
        {
            await Expect(GetAsync(await SignedInAsync(role, SessionEnvironment.Site1), arrival), HttpStatusCode.Forbidden);
        }

        Assert.Equal("0", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'record.view' and entity = 'registration.arrival' and entity_id = '{arrival}'"));
    }
}
