using System.Net;
using System.Text.Json;
using TriageHub.Modules.Research.Internal;
using TriageHub.Synthetic;

namespace TriageHub.Integration.Tests;

/// <summary>
/// Makes the data freeze that the study analysis reads (<c>analysis/freeze/</c>): the whole planned trial of demo data, loaded into the
/// real application with its clock set past the last day, checked, and locked over the real API. Its ids are random, so it is
/// made once and committed; set <c>WRITE_STUDY_FREEZE=1</c> to make a new one, then run the analysis again.
/// </summary>
public sealed class StudyFreezeTests(SessionEnvironment env) : IClassFixture<SessionEnvironment>
{
    private const string LastDay = "2027-02-25";
    private const string Research = "/api/v1/research";

    // Two days later, so that every stay of the last day has ended.
    private static readonly DateTimeOffset Now = new(2027, 2, 27, 10, 0, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public async Task Make_the_freeze_for_the_study_analysis()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("WRITE_STUDY_FREEZE") == "1", "Only when a new freeze is asked for");
        env.Clock.Now = Now.ToUniversalTime();
        await Outputs.LoadAsync(Parameters.Load(), "study", Outputs.DefaultSeed, Now, env.Database.System);
        var analyst = await env.CentralAsync("Analyst");
        Assert.True((await analyst.PostAsync($"{Research}/copy/refresh")).IsSuccessStatusCode);

        // The sites have answered the questions about second registrations up to the last two weeks; the later ones are still open. A
        // planted double was never triaged. A patient with an own triage came back: a real second visit.
        var found = (await env.ScalarAsync($"""
            select string_agg(v.research_id || '=' || (v.triage_count = 0), ',') from analytics.research_visit v
             where v.day <= date '{LastDay}' - 14 and {Checks.Find("duplicate_registration")!.Found}
            """)).Split(',').Select(f => f.Split('=')).ToList();
        Assert.True(found.Count > 20, $"Only {found.Count} suspected double registrations");
        foreach (var (record, answer) in found.Select(f => (f[0], f[1] == "true" ? "duplicate" : "confirmed")))
        {
            var raised = await analyst.PostAsync($"{Research}/queries", new { researchId = record, check = "duplicate_registration", question = "Is this the same visit?" });
            Assert.Equal(HttpStatusCode.Created, raised.StatusCode);
            var query = (await Browser.JsonAsync(raised)).GetProperty("id").GetGuid();
            await Sql.ExecuteAsync(env.Database.Superuser,
                $"update research.data_query set status = 'answered', answer = '{answer}', answered_at = now(), answered_by = raised_by where id = '{query}'");
            Assert.Equal(HttpStatusCode.NoContent, (await analyst.PostAsync($"{Research}/queries/{query}/close")).StatusCode);
        }

        var created = await analyst.PostAsync($"{Research}/freezes", new { label = "Final analysis, demo data of the whole planned study", cutoff = LastDay });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await Browser.JsonAsync(created)).GetProperty("id").GetGuid();
        var directory = Directory.CreateDirectory(Repository.Path("analysis", "freeze")).FullName;
        var freeze = (await Browser.JsonAsync(await analyst.GetAsync($"{Research}/freezes"))).GetProperty("freezes")[0];
        foreach (var name in freeze.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()!))
        {
            var response = await analyst.GetAsync($"{Research}/freezes/{id}/files/{name}");
            await File.WriteAllBytesAsync(Path.Combine(directory, name), await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);
        }
    }
}
