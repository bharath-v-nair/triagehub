using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// ADR 0017 §2: an unknown patient is linked to a real identity later; the link is audited, keeps both patient ids, and
/// can be reversed. TriageHub never issues a UHID: one is linked only if the (fake) eHealth directory or a local
/// patient already has it.
/// </summary>
public sealed class PatientLinkTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<(Browser Browser, Guid Staff)> DeskAsync(Guid? site = null, string role = "DEO")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site ?? SessionEnvironment.Site1, "desk");
        var staff = await env.NewStaffAsync(role, site ?? SessionEnvironment.Site1);
        await browser.SignInAsync(SessionEnvironment.UserName(staff));
        return (browser, staff);
    }

    private static Task<HttpResponseMessage> PostAsync(Browser browser, string path, object body, string? ifMatch = null) =>
        browser.SendAsync(HttpMethod.Post, path, body, activity: true, tweak: r =>
        {
            if (ifMatch is not null)
            {
                r.Headers.Add("If-Match", ifMatch);
            }
        });

    private static async Task<Guid> UnknownAsync(Browser desk)
    {
        var id = Guid.CreateVersion7();
        var response = await PostAsync(desk, "/api/v1/arrivals", RegistrationTests.Register(id,
            new { sex = "male", ageEstimateYears = 40, identifyingMarks = "Scar on left forearm" },
            more: new { isUnknown = true, phoneSkipReason = "unconscious", addressSkipReason = "unconscious" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return id;
    }

    private static async Task<(Guid ArrivalId, Guid PatientId)> KnownAsync(Browser desk)
    {
        var arrival = Guid.CreateVersion7();
        var patient = Guid.CreateVersion7();
        await PostAsync(desk, "/api/v1/arrivals", RegistrationTests.Register(arrival, RegistrationTests.Known(), patient));
        return (arrival, patient);
    }

    private Task<string> PatientOfAsync(Guid arrival) => env.ScalarAsync($"select patient_id from registration.arrival where id = '{arrival}'");

    [Fact]
    public async Task Linking_an_unknown_patient_moves_the_arrival_audits_it_and_bumps_the_version()
    {
        var (desk, staff) = await DeskAsync();
        var unknown = await UnknownAsync(desk);
        var unknownPatient = await PatientOfAsync(unknown);
        var (_, known) = await KnownAsync(desk);

        var response = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known, reason = "Relative identified him" }, "\"1\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Browser.JsonAsync(response);
        Assert.Equal(known, body.GetProperty("patientId").GetGuid());
        Assert.Equal(2, body.GetProperty("version").GetInt32());
        Assert.Equal(known.ToString(), await PatientOfAsync(unknown));
        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from registration.patient_identity_link where unknown_patient_id = '{unknownPatient}' and known_patient_id = '{known}' and linked_by = '{staff}' and reversed_at is null"));
        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from audit.audit_log where action = 'patient.identity_linked' and entity_id = '{unknown}' and actor_id = '{staff}' and after->>'unknownPatientId' = '{unknownPatient}' and after->>'knownPatientId' = '{known}'"));
        Assert.DoesNotContain("Relative", await env.ScalarAsync("select string_agg(after::text, '') from audit.audit_log where action = 'patient.identity_linked'"));
    }

    [Fact]
    public async Task A_link_can_be_reversed_once_and_the_arrival_goes_back_to_the_unknown_patient()
    {
        var (desk, staff) = await DeskAsync();
        var unknown = await UnknownAsync(desk);
        var unknownPatient = await PatientOfAsync(unknown);
        var (_, known) = await KnownAsync(desk);
        await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known }, "\"1\"");

        var undo = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/unlink-patient", new { reason = "Wrong person" }, "\"2\"");
        var again = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/unlink-patient", new { reason = "Wrong person" }, "\"3\"");

        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        Assert.Equal(3, (await Browser.JsonAsync(undo)).GetProperty("version").GetInt32());
        Assert.Equal(unknownPatient, await PatientOfAsync(unknown));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("1", await env.ScalarAsync(
            $"select count(*) from registration.patient_identity_link where unknown_patient_id = '{unknownPatient}' and reversed_by = '{staff}' and reversed_at is not null"));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'patient.identity_unlinked' and entity_id = '{unknown}'"));
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(desk, $"/api/v1/arrivals/{unknown}/unlink-patient", new { }, "\"3\"")).StatusCode);
    }

    [Fact]
    public async Task Linking_needs_the_current_version()
    {
        var (desk, _) = await DeskAsync();
        var unknown = await UnknownAsync(desk);
        var (_, known) = await KnownAsync(desk);

        Assert.Equal(HttpStatusCode.PreconditionRequired, (await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known }, "\"7\"")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known }, "\"1\"")).StatusCode);
    }

    [Fact]
    public async Task An_arrival_whose_patient_is_known_cannot_be_linked_to_another_patient()
    {
        var (desk, _) = await DeskAsync();
        var (arrival, _) = await KnownAsync(desk);
        var (_, other) = await KnownAsync(desk);

        var response = await PostAsync(desk, $"/api/v1/arrivals/{arrival}/link-patient", new { patientId = other }, "\"1\"");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("not_unknown", await Browser.CodeAsync(response));
    }

    [Fact]
    public async Task A_directory_uhid_makes_the_unknown_patient_a_known_one_with_the_ehealth_identity()
    {
        var (desk, _) = await DeskAsync();
        var unknown = await UnknownAsync(desk);

        var response = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { uhid = "SYN-KL-0001" }, "\"1\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SYN-KL-0001/ehealth_search/false/Meenakshi Varma", await env.ScalarAsync(
            $"select p.uhid || '/' || p.uhid_source || '/' || p.is_unknown || '/' || p.name from registration.arrival a join registration.patient p on p.id = a.patient_id where a.id = '{unknown}'"));
    }

    [Fact]
    public async Task A_uhid_that_no_one_has_is_refused_because_triagehub_never_issues_one()
    {
        var (desk, _) = await DeskAsync();
        var unknown = await UnknownAsync(desk);

        var response = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { uhid = "SYN-MADE-UP-1" }, "\"1\"");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("1", await env.ScalarAsync($"select version from registration.arrival where id = '{unknown}'"));
    }

    [Fact]
    public async Task A_known_patient_whose_uhid_was_pending_gets_the_uhid_linked_later()
    {
        var (desk, _) = await DeskAsync();
        var arrival = Guid.CreateVersion7();
        await PostAsync(desk, "/api/v1/arrivals", RegistrationTests.Register(arrival, RegistrationTests.Known(uhid: null)));

        // Its own directory entry: other tests link SYN-KL-0002, which would attach this arrival to their patient.
        var response = await PostAsync(desk, $"/api/v1/arrivals/{arrival}/link-patient", new { uhid = "SYN-KL-0003" }, "\"1\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SYN-KL-0003/linked_later", await env.ScalarAsync(
            $"select p.uhid || '/' || p.uhid_source from registration.arrival a join registration.patient p on p.id = a.patient_id where a.id = '{arrival}'"));
    }

    [Fact]
    public async Task A_new_identity_can_be_given_to_an_unknown_patient()
    {
        var (desk, _) = await DeskAsync();
        var unknown = await UnknownAsync(desk);

        var response = await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient",
            new { newPatient = RegistrationTests.Known("Test Relative Named"), patientId = Guid.CreateVersion7() }, "\"1\"");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Test Relative Named", await env.ScalarAsync($"select p.name from registration.arrival a join registration.patient p on p.id = a.patient_id where a.id = '{unknown}'"));
    }

    [Fact]
    public async Task Another_sites_patient_can_be_linked_only_with_an_exact_lookup()
    {
        var (site1, _) = await DeskAsync();
        var (site2, _) = await DeskAsync(SessionEnvironment.Site2);
        var uhid = $"SYN-K-{Random.Shared.Next(100000, 999999)}";
        var patient = Guid.CreateVersion7();
        await PostAsync(site2, "/api/v1/arrivals", RegistrationTests.Register(newPatient: RegistrationTests.Known(uhid: uhid), patientId: patient));
        var unknown = await UnknownAsync(site1);

        var guess = await PostAsync(site1, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = patient }, "\"1\"");
        var proven = await PostAsync(site1, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = patient, exactLookup = new { uhid } }, "\"1\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, guess.StatusCode);
        Assert.Equal(HttpStatusCode.OK, proven.StatusCode);
    }

    [Fact]
    public async Task A_duplicate_uhid_or_patient_id_when_linking_a_new_identity_is_a_conflict_not_a_crash()
    {
        var (desk, _) = await DeskAsync();
        var uhid = $"SYN-D-{Random.Shared.Next(100000, 999999)}";
        var first = await UnknownAsync(desk);
        var again = await UnknownAsync(desk);
        await PostAsync(desk, $"/api/v1/arrivals/{first}/link-patient", new { newPatient = RegistrationTests.Known(uhid: uhid) }, "\"1\"");

        var response = await PostAsync(desk, $"/api/v1/arrivals/{again}/link-patient", new { newPatient = RegistrationTests.Known(uhid: uhid) }, "\"1\"");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("1", await env.ScalarAsync($"select version from registration.arrival where id = '{again}'"));
    }

    [Fact]
    public async Task Linking_by_uhid_audits_the_exact_lookup()
    {
        var (desk, staff) = await DeskAsync();
        var unknown = await UnknownAsync(desk);

        await PostAsync(desk, $"/api/v1/arrivals/{unknown}/link-patient", new { uhid = "SYN-KL-0002" }, "\"1\"");

        Assert.NotEqual("0", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'patient.exact_lookup' and actor_id = '{staff}'"));
    }

    [Fact]
    public async Task Another_sites_arrival_cannot_be_linked_and_the_wrong_role_is_refused()
    {
        var (site1, _) = await DeskAsync();
        var (site2, _) = await DeskAsync(SessionEnvironment.Site2);
        var (manager, _) = await DeskAsync(role: "HospitalManager");
        var unknown = await UnknownAsync(site1);
        var (_, known) = await KnownAsync(site2);

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(site2, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known }, "\"1\"")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(manager, $"/api/v1/arrivals/{unknown}/link-patient", new { patientId = known }, "\"1\"")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(manager, $"/api/v1/arrivals/{unknown}/unlink-patient", new { reason = "x" }, "\"1\"")).StatusCode);
    }
}
