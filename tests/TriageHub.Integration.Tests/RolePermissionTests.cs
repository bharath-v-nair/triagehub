using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Step R1 (ADR 0022): roles decide permissions. A nurse or a doctor triages and re-triages, and every triage records who and
/// in which role; the role never changes the rules' result. Doctor-only actions answer 403 to a nurse. Already proven
/// elsewhere, not repeated here: a nurse's 403 for an assessment (<c>DoctorWorkspaceTests</c>), MLC confirm and clear
/// (<c>DoctorWorkspaceTests</c>) and a died-in-ED disposition (<c>TriageTests</c>); both roles raising a possible MLC
/// (<c>DoctorWorkspaceTests</c>, <c>ArrivalDetailTests</c>), "doctor seen" by a nurse for a named doctor
/// (<c>CareAreaAndDoctorSeenTests</c>), and reading the board (<c>BoardTests</c>) and the patient page (<c>ArrivalDetailTests</c>).
/// </summary>
public sealed class RolePermissionTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<(Browser Browser, Guid StaffId)> SignedInAsync(string role, string kind = "tablet")
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, kind);
        var staff = await env.NewStaffAsync(role, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    private async Task<Guid> RegisteredAsync() => (await TriageTests.RegisterAsync((await SignedInAsync("DEO", "desk")).Browser)).Id;

    private static async Task<JsonElement> CreatedAsync(Task<HttpResponseMessage> request)
    {
        var response = await request;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    private static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        var response = await browser.SendAsync(HttpMethod.Get, path, activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }

    [Fact]
    public async Task A_nurse_triages_and_a_doctor_re_triages_on_a_tablet_and_each_triage_records_who_and_in_which_role()
    {
        var arrival = await RegisteredAsync();
        var (nurse, nurseId) = await SignedInAsync("Nurse");
        var (doctor, doctorId) = await SignedInAsync("Doctor");
        var path = $"/api/v1/arrivals/{arrival}/triages";

        var first = await CreatedAsync(TriageTests.PostAsync(nurse, path, TriageTests.Triage(env.Clock.Now.AddMinutes(-10))));
        var second = await CreatedAsync(TriageTests.PostAsync(doctor, path, TriageTests.Triage(env.Clock.Now)));

        Assert.Equal((nurseId, "Nurse"), (first.GetProperty("triagedBy").GetGuid(), first.GetProperty("triagedByRole").GetString()));
        Assert.Equal((doctorId, "Doctor"), (second.GetProperty("triagedBy").GetGuid(), second.GetProperty("triagedByRole").GetString()));
        Assert.Equal($"1|{nurseId}|Nurse,2|{doctorId}|Doctor", await env.ScalarAsync(
            $"select string_agg(seq || '|' || triaged_by || '|' || triaged_by_role, ',' order by seq) from triage.triage where arrival_id = '{arrival}'"));

        // The patient page names every triage's author; the board names the latest one's.
        var triages = (await GetAsync(nurse, $"/api/v1/arrivals/{arrival}")).GetProperty("triages").EnumerateArray().ToList();
        Assert.Equal(["Nurse", "Doctor"], triages.Select(t => t.GetProperty("triagedByRole").GetString()));
        Assert.Equal(["Test Nurse", "Test Doctor"], triages.Select(t => t.GetProperty("triagedByName").GetString()));
        var item = (await GetAsync(nurse, "/api/v1/board")).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("arrivalId").GetGuid() == arrival);
        Assert.Equal(("Test Doctor", "Doctor"), (item.GetProperty("triagedByName").GetString(), item.GetProperty("triagedByRole").GetString()));
    }

    [Fact]
    public async Task The_role_of_whoever_triages_never_changes_the_rules_zone_or_the_mismatch_flag()
    {
        var (nurse, _) = await SignedInAsync("Nurse");
        var (doctor, _) = await SignedInAsync("Doctor");
        // A fast heart rate the rules call Red, confirmed Green with a reason: the server keeps the confirmed zone and flags it.
        var under = TriageTests.Triage(env.Clock.Now, "green", "green", TriageTests.Inputs(i => i["heartRate"] = 130), overrideReason: "Looks well");

        var byNurse = await CreatedAsync(TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{await RegisteredAsync()}/triages", under));
        var byDoctor = await CreatedAsync(TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{await RegisteredAsync()}/triages", under));

        foreach (var field in new[] { "serverZone", "confirmedZone" })
        {
            Assert.Equal(byNurse.GetProperty(field).GetString(), byDoctor.GetProperty(field).GetString());
        }

        Assert.Equal("red", byDoctor.GetProperty("serverZone").GetString());
        Assert.True(byNurse.GetProperty("mismatch").GetBoolean());
        Assert.True(byDoctor.GetProperty("mismatch").GetBoolean());
        Assert.True(byDoctor.GetProperty("moreUrgent").GetBoolean());
    }

    [Theory]
    [InlineData("brought_dead")]
    [InlineData("admitted_ward")]
    [InlineData("admitted_icu")]
    [InlineData("discharged")]
    [InlineData("referred_higher_centre")]
    [InlineData("lama_dama")]
    [InlineData("absconded")]
    [InlineData("sent_to_op_fast_track")]
    public async Task A_nurse_cannot_record_any_disposition(string kind)
    {
        var arrival = await RegisteredAsync();
        var (nurse, _) = await SignedInAsync("Nurse");

        Assert.Equal(HttpStatusCode.Forbidden, (await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/disposition", new { kind })).StatusCode);
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from triage.disposition where arrival_id = '{arrival}'"));
    }

    [Fact]
    public async Task A_nurse_cannot_record_a_provisional_diagnosis()
    {
        var arrival = await RegisteredAsync();
        var (nurse, _) = await SignedInAsync("Nurse");
        var body = new { performedAt = env.Clock.Now, kind = "medical", findings = new { }, provisionalDiagnosis = "Viral fever" };

        Assert.Equal(HttpStatusCode.Forbidden, (await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/assessments", body)).StatusCode);
        Assert.Equal("0", await env.ScalarAsync($"select count(*) from triage.doctor_assessment where arrival_id = '{arrival}'"));
    }
}
