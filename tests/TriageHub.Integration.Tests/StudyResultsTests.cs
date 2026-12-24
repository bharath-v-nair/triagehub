using System.Net;
using System.Text.Json;

namespace TriageHub.Integration.Tests;

/// <summary>S21 study results: the files of the analysis as they are, for three roles, linked to a freeze only when it holds the same rows.</summary>
public sealed class StudyResultsTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string Path = "/api/v1/research/results";

    [Fact]
    public async Task The_investigator_reads_the_results_and_the_link_appears_only_for_a_freeze_with_the_same_visits()
    {
        var investigator = await env.CentralAsync("PI");
        var before = await ReadAsync(investigator);
        Assert.Equal("Demonstration on demo data", before.GetProperty("results").GetProperty("label").GetString());
        Assert.Equal(56, before.GetProperty("results").GetProperty("cells").GetArrayLength());
        Assert.Equal(200, before.GetProperty("method").GetProperty("effect").GetProperty("trials").GetInt32());

        var hash = before.GetProperty("results").GetProperty("freeze").GetProperty("visitsSha256").GetString()!;
        await FreezeAsync(1, "Other data", new string('0', 64));
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(investigator)).GetProperty("freeze").ValueKind);
        await FreezeAsync(2, "Final analysis", hash);
        var link = (await ReadAsync(investigator)).GetProperty("freeze");
        Assert.Equal((2, "Final analysis"), (link.GetProperty("number").GetInt32(), link.GetProperty("label").GetString()));
    }

    [Theory]
    [InlineData("Analyst", HttpStatusCode.OK)]
    [InlineData("Biostatistician", HttpStatusCode.OK)]
    [InlineData("Coordinator", HttpStatusCode.Forbidden)]
    [InlineData("Admin", HttpStatusCode.Forbidden)]
    public async Task Only_the_study_team_reads_the_results(string role, HttpStatusCode expected)
    {
        var browser = await env.CentralAsync(role);
        Assert.Equal(expected, (await browser.GetAsync(Path)).StatusCode);
        Assert.Equal(expected, (await browser.GetAsync($"{Path}/report")).StatusCode);
    }

    [Fact]
    public async Task The_report_downloads_as_a_page_that_says_it_is_demo_data()
    {
        var response = await (await env.CentralAsync("PI")).GetAsync($"{Path}/report");
        Assert.Equal(("text/html", "attachment", "triagehub-study-report.html"),
            (response.Content.Headers.ContentType!.MediaType, response.Content.Headers.ContentDisposition!.DispositionType, response.Content.Headers.ContentDisposition.FileName));
        Assert.Contains("Demonstration on demo data", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_investigator_of_one_site_does_not_read_the_results()
    {
        var staff = await env.NewStaffAsync("PI", SessionEnvironment.Site1, SessionEnvironment.TotpSecret);
        var (browser, _) = await env.DeviceBrowserAsync(SessionEnvironment.Site1, "laptop");
        var signIn = await browser.SignInAsync(SessionEnvironment.UserName(staff), totp: SessionEnvironment.TotpAt(env.Clock.GetUtcNow()));
        Assert.Equal(HttpStatusCode.Created, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Path}/report")).StatusCode);
    }

    private static async Task<JsonElement> ReadAsync(Browser browser)
    {
        var response = await browser.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private Task FreezeAsync(int number, string label, string sha256) => Sql.ExecuteAsync(env.Database.Superuser, $"""
        with f as (insert into research.freeze (id, number, label, cutoff, criteria, counts, open_queries, created_by, created_at)
          values (gen_random_uuid(), {number}, '{label}', '2026-10-10', '{"{}"}', '{"{}"}', 0, gen_random_uuid(), now()) returning id)
        insert into research.freeze_file (freeze_id, name, rows, bytes, sha256, content) select id, 'visits.csv', 1, 1, '{sha256}', '\x00' from f
        """);
}
