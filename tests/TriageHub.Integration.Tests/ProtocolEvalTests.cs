using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The search and the refusals of the protocol assistant (ADR 0031 § Evaluation), against PostgreSQL + pgvector: 60 questions
/// from <c>eval-set.json</c>, recall@5 and MRR read from the question log. The local hashing embedder is used, so the numbers
/// measure the pipeline, not Gemini's embeddings. The answers of a real model are scored in <see cref="ProtocolQualityTests"/>.
/// </summary>
public sealed class ProtocolEvalTests(SessionEnvironment env, ITestOutputHelper output) : IClassFixture<SessionEnvironment>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly EvalSet Set = JsonSerializer.Deserialize<EvalSet>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Protocol", "eval-set.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public async Task Search_and_refusals_meet_their_floors()
    {
        await using var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" });
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var ranks = new List<int?>();
        var missed = new List<string>();
        int refusedRight = 0, falseRefusals = 0;

        foreach (var row in Set.Questions)
        {
            var reply = await AskAsync(api, caller, row.Q);
            if (row.Expect == "refuse")
            {
                refusedRight += reply.Outcome == ProtocolOutcomes.Refused && reply.Refusal == row.Refusal ? 1 : 0;
                continue;
            }

            falseRefusals += reply.Outcome == ProtocolOutcomes.Refused ? 1 : 0;
            Assert.False(reply.CacheHit, row.Id); // a cache hit skips retrieval and would score as a miss
            var retrieved = await Sql.ScalarAsync<string[]>(env.Database.Superuser, $"select retrieved from ai.protocol_question where id = '{reply.QuestionId}'");
            Assert.InRange(retrieved.Length, 0, 5);
            var rank = Array.FindIndex(retrieved, row.Gold!.Contains);
            missed.AddRange(rank < 0 ? [row.Id] : []);
            ranks.Add(rank < 0 ? null : rank + 1);
        }

        var refuseRows = Set.Questions.Count(q => q.Expect == "refuse");
        var recall = ranks.Count(r => r is not null) / (double)ranks.Count;
        var mrr = ranks.Sum(r => r is null ? 0 : 1.0 / r.Value) / ranks.Count;
        output.WriteLine($"Protocol eval (corpus {Set.CorpusVersion}, embedder: hashing, Replay): recall@5 {recall:P1}, MRR {mrr:F3}; " +
            $"refusals {refusedRight}/{refuseRows}, false refusals {falseRefusals}/{ranks.Count}; " +
            $"retrieval missed: {string.Join(", ", missed)}");

        Assert.Equal(refuseRows, refusedRight);
        Assert.Equal(0, falseRefusals);
        Assert.True(recall >= 0.95, $"recall@5 {recall:P1}; missed {string.Join(", ", missed)}");
        Assert.True(mrr >= 0.80, $"MRR {mrr:F3}");
    }

    private static async Task<ProtocolReply> AskAsync(ApiFactory api, AiCaller caller, string question)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(caller.SiteId), Cancel);
        var reply = await scope.ServiceProvider.GetRequiredService<ProtocolAssistant>().AskAsync(caller, question, Cancel);
        return reply;
    }

    private sealed record EvalQuestion(string Id, string Expect, string Q, string[]? Gold, string? Refusal);

    private sealed record EvalSet(string CorpusVersion, EvalQuestion[] Questions);
}
