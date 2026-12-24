using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>Shift handover (ADR 0044): everyone who is still here is on the sheet, gaps are shown, and only an approval saves.</summary>
public sealed class HandoverTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private async Task<Browser> SignedInAsync(string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync(role, site)))).StatusCode);
        return browser;
    }

    private static async Task<JsonElement> DraftAsync(Browser browser, string areas = "all")
    {
        var response = await browser.GetAsync($"/api/v1/handover/draft?areas={areas}", activity: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Browser.JsonAsync(response)).Clone();
    }

    private static JsonElement Patient(JsonElement draft, Guid arrival) => draft.GetProperty("patients").EnumerateArray().Single(p => p.GetProperty("arrivalId").GetGuid() == arrival);

    private static bool Has(JsonElement draft, Guid arrival) => draft.GetProperty("patients").EnumerateArray().Any(p => p.GetProperty("arrivalId").GetGuid() == arrival);

    private static string[] ToDo(JsonElement patient) => [.. patient.GetProperty("toDo").EnumerateArray().Select(t => t.GetProperty("kind").GetString()!)];

    private static string[] Missing(JsonElement patient) => [.. patient.GetProperty("missing").EnumerateArray().Select(t => t.GetString()!)];

    private static Task<HttpResponseMessage> ApproveAsync(Browser browser, JsonElement draft, object[]? patients = null, Guid[]? closedLeft = null, string areas = "all") =>
        TriageTests.PostAsync(browser, "/api/v1/handover/approve", new
        {
            areas,
            fingerprint = draft.GetProperty("fingerprint").GetString(),
            preparedAt = draft.GetProperty("preparedAt").GetDateTimeOffset(),
            patients = patients ?? [],
            closedLeft = closedLeft ?? [],
        });

    private async Task<Guid> TriagedAsync(Browser desk, Browser nurse, string zone, Action<System.Text.Json.Nodes.JsonObject>? change = null)
    {
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        var response = await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, zone, zone, TriageTests.Inputs(change)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return arrival;
    }

    [Fact]
    public async Task Every_open_patient_is_on_the_sheet_and_a_patient_without_triage_is_in_every_area()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var (untriaged, _) = await TriageTests.RegisterAsync(desk);
        var red = await TriagedAsync(desk, nurse, "red");
        var green = await TriagedAsync(desk, nurse, "green");

        var all = await DraftAsync(nurse);
        var board = await Browser.JsonAsync(await nurse.GetAsync("/api/v1/board", activity: true));
        Assert.Equal(board.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("arrivalId").GetGuid()).Order(),
            all.GetProperty("patients").EnumerateArray().Select(p => p.GetProperty("arrivalId").GetGuid()).Order());

        var greenOnly = await DraftAsync(nurse, "green");
        Assert.True(Has(greenOnly, untriaged) && Has(greenOnly, green));
        Assert.False(Has(greenOnly, red));

        var first = Patient(all, untriaged);
        Assert.Contains("triage", Missing(first));
        Assert.Contains("triage", ToDo(first));
        Assert.Contains("doctor", ToDo(Patient(all, red)));
    }

    [Fact]
    public async Task Facts_come_from_the_records_and_a_missing_one_is_named()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var doctor = await SignedInAsync("Doctor", SessionEnvironment.Site1);
        var giver = await env.NewStaffAsync("Nurse", SessionEnvironment.Site1);
        var arrival = await TriagedAsync(desk, nurse, "yellow", i => { i["spo2"] = null; i["heartRate"] = 112; i["otherComplaint"] = "Cough for a week"; });
        var before = Patient(await DraftAsync(nurse), arrival);
        Assert.Equal(["spo2", "doctor_note"], Missing(before));

        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "medical", findings = new { rs = new { text = "Crepitations right base" }, cvs = new { nad = true } }, provisionalDiagnosis = "Pneumonia" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments",
            new { what = "Oxygen", doseRoute = "4 L/min", givenAt = env.Clock.Now, givenBy = giver })).StatusCode);

        var facts = Patient(await DraftAsync(nurse), arrival).GetProperty("facts").EnumerateArray().ToDictionary(f => f.GetProperty("id").GetString()!, f => f.GetProperty("text").GetString()!);
        Assert.Contains("HR 112 /min", facts["V1"], StringComparison.Ordinal);
        Assert.DoesNotContain("SpO2", facts["V1"], StringComparison.Ordinal);
        Assert.Equal("Cough for a week", facts["C2"]);
        Assert.Equal("Crepitations right base", facts["N1"]);
        Assert.Equal("No abnormality detected", facts["N2"]);
        Assert.Equal("Pneumonia", facts["D1"]);
        Assert.Equal("Oxygen, 4 L/min", facts["M1"]);
    }

    [Fact]
    public async Task Nothing_is_saved_before_the_approval_and_the_approval_is_audited_without_the_text()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site2);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site2, "tablet");
        var arrival = await TriagedAsync(desk, nurse, "green");
        var count = await env.ScalarAsync("select count(*) from handover.sheet");
        var draft = await DraftAsync(nurse);
        Assert.Equal(count, await env.ScalarAsync("select count(*) from handover.sheet"));
        Assert.Equal("1", await env.ScalarAsync($"select count(*) from audit.audit_log where action = 'record.view' and entity_id = '{arrival}' and after ->> 'via' = 'handover'"));

        var response = await ApproveAsync(nurse, draft, [new { arrivalId = arrival, note = "Mother is in the hall", newItems = new[] { "Ask for the old X-ray" } }]);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await Browser.JsonAsync(response)).GetProperty("id").GetGuid();
        var audit = await env.ScalarAsync($"select after::text from audit.audit_log where action = 'handover.approved' and entity_id = '{id}'");
        Assert.Contains("\"itemsAdded\": 1", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("X-ray", audit, StringComparison.Ordinal);

        var latest = await Browser.JsonAsync(await nurse.GetAsync("/api/v1/handover/latest", activity: true));
        var saved = latest.GetProperty("sheets")[0].GetProperty("content").GetProperty("patients").EnumerateArray().Single(p => p.GetProperty("arrivalId").GetGuid() == arrival);
        Assert.Equal("Mother is in the hall", saved.GetProperty("note").GetString());
        Assert.NotEqual("", saved.GetProperty("displayName").GetString());
        // The name is read when the sheet is opened; the stored sheet has none.
        Assert.Equal("False", await env.ScalarAsync($"select content::text like '%displayName%' from handover.sheet where id = '{id}'"));
    }

    [Fact]
    public async Task A_record_that_changed_after_the_draft_stops_the_approval()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var arrival = await TriagedAsync(desk, nurse, "green");
        var draft = await DraftAsync(nurse);
        env.Clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(draft.GetProperty("fingerprint").GetString(), (await DraftAsync(nurse)).GetProperty("fingerprint").GetString());

        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages", TriageTests.Triage(env.Clock.Now, "red", "red"))).StatusCode);
        var response = await ApproveAsync(nurse, draft);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("records_changed", await Browser.CodeAsync(response));
    }

    [Fact]
    public async Task An_open_item_comes_back_until_a_person_closes_it_also_when_the_patient_has_left()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var arrival = await TriagedAsync(desk, nurse, "green");
        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, await DraftAsync(nurse), [new { arrivalId = arrival, newItems = new[] { "Call the family" } }])).StatusCode);

        var second = await DraftAsync(nurse);
        var item = Assert.Single(Patient(second, arrival).GetProperty("carried").EnumerateArray());
        Assert.Equal("Call the family", item.GetProperty("text").GetString());
        // An approval that does not close it leaves it open.
        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, second)).StatusCode);

        await Sql.ExecuteAsync(env.Database.Superuser, $"update triage.arrival_state set status = 'closed', stage = 'closed' where arrival_id = '{arrival}'");
        var third = await DraftAsync(nurse);
        Assert.False(Has(third, arrival));
        var left = Assert.Single(third.GetProperty("left").EnumerateArray(), l => l.GetProperty("arrivalId").GetGuid() == arrival);

        Assert.NotEqual("", left.GetProperty("token").GetString());
        Assert.NotEqual("", left.GetProperty("displayName").GetString());

        // Not on this sheet, so it cannot be closed for a patient it does not belong to.
        var stays = await TriagedAsync(desk, nurse, "green");
        third = await DraftAsync(nurse);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(nurse, third, [new { arrivalId = stays, closedItems = new[] { left.GetProperty("id").GetGuid() } }])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(nurse, third, [new { arrivalId = stays, note = "a\0b" }])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(nurse, third, closedLeft: [Guid.NewGuid()])).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, third, closedLeft: [left.GetProperty("id").GetGuid()])).StatusCode);
        Assert.DoesNotContain((await DraftAsync(nurse)).GetProperty("left").EnumerateArray(), l => l.GetProperty("arrivalId").GetGuid() == arrival);
    }

    [Fact]
    public async Task Only_nurses_and_doctors_of_the_site_and_an_approved_sheet_is_never_changed()
    {
        var desk = await SignedInAsync("DEO", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.GetAsync("/api/v1/handover/draft", activity: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.GetAsync("/api/v1/handover/latest", activity: true)).StatusCode);

        var nurse = await SignedInAsync("Nurse", SessionEnvironment.Site1, "tablet");
        var arrival = await TriagedAsync(desk, nurse, "yellow");
        var draft = await DraftAsync(nurse);
        var other = await SignedInAsync("Doctor", SessionEnvironment.Site2);
        Assert.False(Has(await DraftAsync(other), arrival));
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(other, draft)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, draft)).StatusCode);
        // A later sheet of another area does not hide this one from the nurse of the yellow area.
        env.Clock.Now += TimeSpan.FromSeconds(1);
        var green = await DraftAsync(nurse, "green");
        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, green, areas: "green")).StatusCode);
        async Task<string[]> LatestAsync(string areas) => [.. (await Browser.JsonAsync(await nurse.GetAsync($"/api/v1/handover/latest?areas={areas}", activity: true)))
            .GetProperty("sheets").EnumerateArray().Select(s => s.GetProperty("areas")[0].GetString()!)];
        Assert.Equal(["all"], await LatestAsync("yellow"));
        Assert.Equal(["green"], await LatestAsync("green"));
        Assert.Equal(["green", "all"], await LatestAsync("all"));
        Assert.Equal(HttpStatusCode.BadRequest, (await nurse.GetAsync("/api/v1/handover/latest?areas=blue", activity: true)).StatusCode);
        foreach (var change in new[] { "update handover.sheet set approver_name = 'x'", "delete from handover.sheet", "update handover.open_item set body = 'x'", "delete from handover.open_item", "delete from handover.item_closed" })
        {
            var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Sql.ExecuteAsync(env.Database.Superuser, change));
            Assert.Contains("never changed", refused.MessageText, StringComparison.Ordinal);
        }
    }
}
