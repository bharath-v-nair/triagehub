using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>The agent's lines through the API (ADR 0044 §2 to §6): one patient, masked, checked, and only on the sheet when a person approves.</summary>
public sealed class HandoverLinesTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Read = """{"read":["triage_notes","doctor_notes"],"lines":[]}""";
    private const string Answer = """
        {"read":[],"lines":[
          {"part":"background","source":"N1","quote":"Crepitations right"},
          {"part":"background","source":"N1","quote":"Crepitations both sides"},
          {"part":"background","source":"M1","quote":"Oxygen, 4 L/min"}]}
        """;

    private ApiFactory Api(IChatClient? model, string mode = "Replay") => env.Create(new Dictionary<string, string> { ["Ai:Mode"] = mode, ["Ai:FeaturesOnByDefault"] = "true" },
        services: services =>
        {
            if (model is not null)
            {
                services.RemoveAllKeyed<IChatClient>(AiGateway.ClientKey);
                services.AddKeyedSingleton(AiGateway.ClientKey, model);
            }
        });

    private async Task<Browser> SignedInAsync(ApiFactory api, string role, Guid site, string kind = "desk")
    {
        var (browser, _) = await env.DeviceBrowserAsync(site, kind, api);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync(role, site)))).StatusCode);
        return browser;
    }

    /// <summary>A patient with a doctor's note and a treatment.</summary>
    private async Task<(Guid Arrival, Browser Nurse)> PatientAsync(ApiFactory api, Guid site)
    {
        var (desk, nurse, doctor) = (await SignedInAsync(api, "DEO", site), await SignedInAsync(api, "Nurse", site, "tablet"), await SignedInAsync(api, "Doctor", site));
        var (arrival, _) = await TriageTests.RegisterAsync(desk);
        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(nurse, $"/api/v1/arrivals/{arrival}/triages",
            TriageTests.Triage(env.Clock.Now, "yellow", "yellow", TriageTests.Inputs(i => i["otherComplaint"] = "Cough, call 9847012345")))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/assessments",
            new { performedAt = env.Clock.Now, kind = "medical", findings = new { rs = new { text = "Crepitations right base" } }, provisionalDiagnosis = "Pneumonia" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await TriageTests.PostAsync(doctor, $"/api/v1/arrivals/{arrival}/treatments",
            new { what = "Oxygen", doseRoute = "4 L/min", givenAt = env.Clock.Now, givenBy = await env.NewStaffAsync("Nurse", site) })).StatusCode);
        return (arrival, nurse);
    }

    private static Task<HttpResponseMessage> AskAsync(Browser browser, Guid arrival) => browser.PostAsync($"/api/v1/handover/patients/{arrival}/lines", new { });

    private static async Task<HttpResponseMessage> ApproveAsync(Browser nurse, Guid arrival, params object[] lines)
    {
        var draft = await Browser.JsonAsync(await nurse.GetAsync("/api/v1/handover/draft?areas=all", activity: true));
        return await TriageTests.PostAsync(nurse, "/api/v1/handover/approve", new
        {
            areas = "all",
            fingerprint = draft.GetProperty("fingerprint").GetString(),
            preparedAt = draft.GetProperty("preparedAt").GetDateTimeOffset(),
            patients = new[] { new { arrivalId = arrival, lines } },
            closedLeft = Array.Empty<Guid>(),
        });
    }

    [Fact]
    public async Task Checked_lines_come_back_and_nothing_that_names_the_patient_or_the_zone_is_sent()
    {
        using var model = new DataAssistantTests.Model(Read, Answer);
        await using var api = Api(model);
        var (arrival, nurse) = await PatientAsync(api, SessionEnvironment.Site1);

        var response = await AskAsync(nurse, arrival);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Browser.JsonAsync(response);

        Assert.Equal("lines", body.GetProperty("outcome").GetString());
        var line = Assert.Single(body.GetProperty("lines").EnumerateArray().ToList());
        Assert.Equal(("line1", "Crepitations right base", "N1"), (line.GetProperty("id").GetString(), line.GetProperty("quote").GetString(), line.GetProperty("source").GetString()));
        Assert.Equal(["quote_not_found", "source_not_read"], body.GetProperty("removed").EnumerateArray().Select(r => r.GetString()!)); // the treatments were never read

        var sent = string.Join('\n', model.Sent.SelectMany(c => c).Where(m => m.Role != ChatRole.System).Select(m => m.Text));
        var token = await env.ScalarAsync($"select token from registration.arrival where id = '{arrival}'");
        Assert.Contains("Crepitations right base", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("9847012345", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("yellow", sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(token, sent, StringComparison.Ordinal);
        Assert.DoesNotContain(arrival.ToString(), sent, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("shift-handover", await env.ScalarAsync($"select feature from ai.call where id = '{body.GetProperty("callId").GetGuid()}'"));
    }

    /// <summary>The server ends an idle transaction after 30 seconds, and a run may take 45.</summary>
    [Fact]
    public async Task No_transaction_is_open_while_the_model_answers()
    {
        using var answers = new DataAssistantTests.Model(Read, Answer);
        var open = new List<string>();
        using var model = new Watched(answers, async () => open.Add(await env.ScalarAsync(
            "select count(*)::text from pg_stat_activity where datname = current_database() and pid <> pg_backend_pid() and state like 'idle in transaction%'")));
        await using var api = Api(model);
        var (arrival, nurse) = await PatientAsync(api, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(nurse, arrival)).StatusCode);
        Assert.Equal(["0", "0"], open);
    }

    private sealed class Watched(IChatClient inner, Func<Task> look) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            await look();
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
    }

    [Fact]
    public async Task An_approved_line_is_checked_again_and_stored_with_the_persons_edit()
    {
        using var model = new DataAssistantTests.Model(Read, Answer);
        await using var api = Api(model);
        var (arrival, nurse) = await PatientAsync(api, SessionEnvironment.Site2);

        object Line(string text, string? edited = null) => new { part = "background", source = "N1", quote = text, edited };
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(nurse, arrival, Line("Crepitations both bases"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(nurse, arrival, Line("right base"))).StatusCode); // not the whole sentence that was ticked
        var approved = await ApproveAsync(nurse, arrival, Line("Crepitations right base", "Creps right, on oxygen"));
        Assert.Equal(HttpStatusCode.Created, approved.StatusCode);
        var id = (await Browser.JsonAsync(approved)).GetProperty("id").GetGuid();

        var latest = await Browser.JsonAsync(await nurse.GetAsync("/api/v1/handover/latest?areas=all", activity: true));
        Assert.Contains("Creps right, on oxygen", latest.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("Crepitations right base", latest.GetRawText(), StringComparison.Ordinal);
        var audit = await env.ScalarAsync($"select after::text from audit.audit_log where action = 'handover.approved' and entity_id = '{id}'");
        Assert.Contains("\"linesEdited\": 1", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("Creps", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_ai_off_or_down_the_answer_says_so_and_the_sheet_still_works()
    {
        await using var off = Api(null, "Off");
        var (arrival, nurse) = await PatientAsync(off, SessionEnvironment.Site1);
        Assert.Equal("off", (await Browser.JsonAsync(await AskAsync(nurse, arrival))).GetProperty("outcome").GetString());
        Assert.Equal(HttpStatusCode.Created, (await ApproveAsync(nurse, arrival)).StatusCode);

        await using var down = Api(null); // replay with no recording for this patient
        var other = await SignedInAsync(down, "Nurse", SessionEnvironment.Site1, "tablet");
        Assert.Equal("unavailable", (await Browser.JsonAsync(await AskAsync(other, arrival))).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Only_a_nurse_or_doctor_of_the_hospital_gets_lines()
    {
        using var model = new DataAssistantTests.Model(Read, Answer);
        await using var api = Api(model);
        var (arrival, _) = await PatientAsync(api, SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(await SignedInAsync(api, "DEO", SessionEnvironment.Site1), arrival)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(await SignedInAsync(api, "Nurse", SessionEnvironment.Site2, "tablet"), arrival)).StatusCode);
        Assert.Empty(model.Sent);
    }
}
