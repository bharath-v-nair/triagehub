using System.Net;

namespace TriageHub.Integration.Tests;

/// <summary>The open demo (ADR 0028) on a very small server: a visitor cannot fill the database with freezes that nobody can delete.</summary>
public sealed class DemoFreezeTests(QualityTests.Environment env) : IClassFixture<QualityTests.Environment>
{
    private const string Freezes = "/api/v1/research/freezes";

    [Fact]
    public async Task The_demo_keeps_five_freezes_named_by_the_server_and_limits_downloads_and_refreshes()
    {
        await using var api = env.Session.Create(new() { ["Demo:Enabled"] = "true" });
        var (analyst, _) = await env.Session.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop", api);
        var staff = await env.Session.NewStaffAsync("Analyst", null, SessionEnvironment.TotpSecret);
        Assert.True((await analyst.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Session.Clock.GetUtcNow()))).IsSuccessStatusCode);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Created, (await analyst.PostAsync(Freezes, new { label = $"typed {i}", cutoff = "2026-07-05" })).StatusCode);
        }

        await RefusedAsync(await analyst.PostAsync(Freezes, new { label = "sixth", cutoff = "2026-07-05" }));
        var list = (await Browser.JsonAsync(await analyst.GetAsync(Freezes))).GetProperty("freezes").EnumerateArray().ToList();
        Assert.Equal(["Demo freeze 5", "Demo freeze 4", "Demo freeze 3", "Demo freeze 2", "Demo freeze 1"], list.Select(f => f.GetProperty("label").GetString()!));

        var file = $"{Freezes}/{list[0].GetProperty("id").GetGuid()}/files/README.txt";
        for (var i = 0; i < 60; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await analyst.GetAsync(file)).StatusCode);
        }

        await RefusedAsync(await analyst.GetAsync(file));
        await RefusedAsync(await analyst.PostAsync("/api/v1/research/copy/refresh"));
    }

    private static async Task RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("demo_limit", (await Browser.JsonAsync(response)).GetProperty("code").GetString());
    }
}
