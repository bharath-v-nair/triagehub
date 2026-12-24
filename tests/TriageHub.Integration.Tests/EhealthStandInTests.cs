using System.Net;
using System.Text.Json;
using TriageHub.EhealthStandIn;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The demo journey against the eHealth stand-in through the HTTP adapter (ADR 0012, ADR 0017 §1): registration prefills
/// from it, an outage never blocks registration, and a disposition's visit summary shows up on the stand-in's page.
/// Own class, so its own database: the sender here sends every queued summary in it.
/// </summary>
public sealed class EhealthStandInTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ApiFactory HttpAdapter(StandInHost standIn) => env.Create(new()
    {
        ["Ehealth:Adapter"] = "Http",
        ["Ehealth:BaseUrl"] = standIn.BaseUrl.ToString(),
        ["Ehealth:PublicBaseUrl"] = "http://localhost:8090/",
    });

    [Fact]
    public async Task Registration_prefills_from_the_stand_in_and_goes_on_without_it_when_it_is_down()
    {
        await using var standIn = await StandInHost.StartAsync();
        using var api = HttpAdapter(standIn);
        var (desk, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk", api);
        await desk.SignInAsync(SessionEnvironment.UserName(await env.NewStaffAsync("DEO", SessionEnvironment.Site1)));

        // SYN-KL-0007 is only in the stand-in, not in the in-process fake.
        var found = await SearchAsync(desk, "SYN-KL-0007");
        standIn.State.Mode = OutageMode.Down;
        var down = await SearchAsync(desk, "Varma");
        var registered = await desk.SendAsync(HttpMethod.Post, "/api/v1/arrivals",
            RegistrationTests.Register(newPatient: RegistrationTests.Known(), patientId: Guid.CreateVersion7()), activity: true);

        Assert.True(found.GetProperty("directoryAvailable").GetBoolean());
        var match = Assert.Single(found.GetProperty("items").EnumerateArray(), i => i.GetProperty("source").GetString() == "ehealth");
        // No age here: the API works it out from the birth date on its test clock, which is not today (the contract tests check it).
        Assert.Equal("SYN-KL-0007|Lakshmi Pillai|female|00000 77777",
            $"{match.GetProperty("uhid")}|{match.GetProperty("name")}|{match.GetProperty("sex")}|{match.GetProperty("phone")}");
        Assert.True(match.GetProperty("ageYears").GetInt32() is > 0 and <= 27);
        Assert.False(down.GetProperty("directoryAvailable").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
    }

    [Fact]
    public async Task A_disposition_reaches_the_stand_in_page_and_the_record_link_points_at_it()
    {
        await using var standIn = await StandInHost.StartAsync();
        using var api = HttpAdapter(standIn);
        var visits = new VisitScenario(env);
        var (doctor, doctorId) = await visits.StaffAsync("Doctor", SessionEnvironment.Site1);
        var uhid = VisitScenario.UniqueUhid();
        var arrival = await visits.TriagedAsync(SessionEnvironment.Site1,
            RegistrationTests.Register(newPatient: RegistrationTests.Known(uhid: uhid), patientId: Guid.CreateVersion7()));
        await visits.CloseAsync(doctor, doctorId, arrival, "Acute asthma", "admitted_ward");
        await visits.DrainOutboxAsync();

        // The sender takes 20 due summaries per batch, oldest first, from a database other tests share: send until ours goes.
        var row = $"from integration.ehealth_visit_summary where arrival_id = '{arrival}'";
        for (var batch = 0; batch < 20 && await env.ScalarAsync($"select status {row}") == "queued"; batch++)
        {
            Assert.True(await visits.SendSummariesAsync(api) >= 1);
        }

        var reference = await env.ScalarAsync($"select adapter_ref {row}");
        Assert.Equal("sent", await env.ScalarAsync($"select status {row}"));
        var received = Assert.Single(standIn.State.Received, r => r.Uhid == uhid);
        Assert.Equal(reference, received.Id);
        Assert.Equal(await env.ScalarAsync($"select id::text {row}"), received.Bundle["identifier"]!["value"]!.GetValue<string>());

        using var page = new HttpClient { BaseAddress = standIn.BaseUrl };
        var html = await page.GetStringAsync("", Ct);
        Assert.Contains(uhid, html, StringComparison.Ordinal);
        Assert.Contains("admitted_ward", html, StringComparison.Ordinal);
        Assert.Contains("Acute asthma", html, StringComparison.Ordinal);
        Assert.Contains("&quot;resourceType&quot;: &quot;Bundle&quot;", html, StringComparison.Ordinal);
        var raw = JsonDocument.Parse(await page.GetStringAsync($"fhir/Bundle/{reference}", Ct)).RootElement;
        Assert.Equal("Bundle", raw.GetProperty("resourceType").GetString());

        var (apiDoctor, _) = await DoctorOnAsync(api);
        var previous = await VisitScenario.GetAsync(apiDoctor, $"/api/v1/arrivals/{arrival}/previous-visits");
        Assert.Equal($"http://localhost:8090/patients/{uhid}", previous.GetProperty("ehealthLink").GetString());
    }

    [Fact]
    public void The_stand_in_keeps_only_the_newest_summaries()
    {
        var state = new StandInState();
        for (var i = 1; i <= StandInState.MaxReceived + 5; i++)
        {
            state.Receive($"summary-{i}", "SYN-KL-0007", [], DateTimeOffset.UnixEpoch);
        }

        Assert.True(StandInState.MaxReceived <= 100, "The page shows them all and the hosted demo gives it 48 MB: run the cold-start test before you raise this.");
        Assert.Equal(StandInState.MaxReceived, state.Received.Count);
        Assert.Equal($"summary-{StandInState.MaxReceived + 5}", state.Received[0].SummaryId);
    }

    private async Task<(Browser Browser, Guid Staff)> DoctorOnAsync(ApiFactory api)
    {
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "desk", api);
        var staff = await env.NewStaffAsync("Doctor", SessionEnvironment.Site1);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff))).StatusCode);
        return (browser, staff);
    }

    private static async Task<JsonElement> SearchAsync(Browser browser, string q)
    {
        var response = await browser.GetAsync($"/api/v1/patients/search?q={Uri.EscapeDataString(q)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Browser.JsonAsync(response);
    }
}
