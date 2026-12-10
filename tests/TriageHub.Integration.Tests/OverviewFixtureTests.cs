using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The S8 e2e fixture (<c>web/e2e/s8-overview.json</c>) is the real <c>GET /overview/sites</c> answer for the synthetic demo
/// (seed 11, 14:00 IST on 10 Nov 2026), lowered zones included. Set <c>WRITE_S8_FIXTURE=1</c> to rewrite it after a change to
/// the overview or the generator; otherwise this test fails when the two drift apart. Owns its database: nothing else adds rows.
/// </summary>
public sealed class OverviewFixtureTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 14, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly string Fixture = Repository.Path("web", "e2e", "s8-overview.json");

    [Fact]
    public async Task The_e2e_fixture_is_the_real_overview_answer_for_the_demo_data()
    {
        env.Clock.Now = Now.ToUniversalTime();
        await Outputs.LoadAsync(Parameters.Load(), "demo", 11, Now, env.Database.System, poolSize: 2);
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var staff = await env.NewStaffAsync("Coordinator", null, SessionEnvironment.TotpSecret);
        Assert.Equal(HttpStatusCode.Created, (await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(Now))).StatusCode);

        var response = await browser.GetAsync("/api/v1/overview/sites");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;

        if (Environment.GetEnvironmentVariable("WRITE_S8_FIXTURE") == "1")
        {
            await File.WriteAllTextAsync(Fixture, answer.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n",
                TestContext.Current.CancellationToken);
        }

        // The demo lowers zones (ADR 0023), so the current period shows real lowering figures at the TriageHub sites.
        var lowered = answer["sites"]!.AsArray().Sum(s => s!["periods"]!.AsArray()
            .Where(p => p!["state"]!.GetValue<string>() == "current").Sum(p => p!["lowering"]!["lowered"]!.GetValue<int>()));
        Assert.True(lowered > 0, "the demo data lowers no zone");

        var committed = JsonNode.Parse(await File.ReadAllTextAsync(Fixture, TestContext.Current.CancellationToken));
        Assert.True(JsonNode.DeepEquals(committed, answer), "web/e2e/s8-overview.json is not the real answer: rerun this test with WRITE_S8_FIXTURE=1");
    }
}
