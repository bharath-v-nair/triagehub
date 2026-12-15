using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Integration.Tests;

/// <summary>
/// The protocol assistant's eval (ADR 0031 § Evaluation), on Replay against PostgreSQL + pgvector: 60 questions from
/// <c>eval-set.json</c>. Retrieval (recall@5, MRR, read from the question log) and answers (correct refusal, verified
/// quote, cites a gold chunk) are scored apart. Replay embeds with the local hashing embedder, so the retrieval numbers
/// measure the pipeline, not Gemini's embeddings. The floors are the measured scores, so a drop fails CI.
/// </summary>
public sealed partial class ProtocolEvalTests(SessionEnvironment env, ITestOutputHelper output) : IClassFixture<SessionEnvironment>
{
    private const string RecordVariable = "PROTOCOL_RECORD";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly EvalSet Set = JsonSerializer.Deserialize<EvalSet>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Protocol", "eval-set.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public async Task Retrieval_and_answers_meet_their_floors_on_replay()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable(RecordVariable) is not null, "recording run");
        var api = Api(model: null);
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var ranks = new List<int?>();
        var missed = new List<string>();
        int refusedRight = 0, falseRefusals = 0, verified = 0, citesGold = 0;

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
            verified += reply.Outcome == ProtocolOutcomes.Answered ? 1 : 0;
            citesGold += reply.Citations.Any(c => row.Gold!.Contains(c.ChunkId)) ? 1 : 0;
        }

        var refuseRows = Set.Questions.Count(q => q.Expect == "refuse");
        var recall = ranks.Count(r => r is not null) / (double)ranks.Count;
        var mrr = ranks.Sum(r => r is null ? 0 : 1.0 / r.Value) / ranks.Count;
        output.WriteLine($"Protocol eval (corpus {Set.CorpusVersion}, embedder: hashing, Replay): recall@5 {recall:P1}, MRR {mrr:F3}; " +
            $"refusals {refusedRight}/{refuseRows}, false refusals {falseRefusals}/{ranks.Count}; quote-check plumbing (rule-written answers, not answer quality) " +
            $"{verified}/{ranks.Count}; retrieval missed: {string.Join(", ", missed)}");

        Assert.Equal(refuseRows, refusedRight);
        Assert.Equal(0, falseRefusals);
        Assert.True(recall >= 0.95, $"recall@5 {recall:P1}; missed {string.Join(", ", missed)}");
        Assert.True(mrr >= 0.80, $"MRR {mrr:F3}");
        // Plumbing, not answer quality: the recorded answers quote the gold chunk by rule, so these prove the replay keys,
        // the quote check and the citation mapping hold end to end. Answer quality needs a live-model run.
        Assert.Equal(ranks.Count(r => r is not null), verified);
        Assert.Equal(verified, citesGold);
    }

    /// <summary>
    /// Writes <c>Recordings/protocol-assistant@v1.json</c>: run with <c>PROTOCOL_RECORD=&lt;path&gt;</c>. The answers are
    /// hand-written by rule (no model): quote the first line of the best-ranked gold source, or <c>not_found</c> when
    /// retrieval missed every gold chunk. Re-run after a corpus, prompt or retrieval change, review the diff, commit.
    /// </summary>
    [Fact]
    public async Task Record_the_hand_written_answers()
    {
        var path = Environment.GetEnvironmentVariable(RecordVariable);
        Assert.SkipWhen(path is null, $"set {RecordVariable} to write the recording");
        var model = new GoldModel();
        var api = Api(model);
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var row in Set.Questions.Where(q => q.Expect == "answer"))
        {
            model.Row = row; // keyed on the row, not the text: the masker may change the question ("called three" reads as a name)
            await AskAsync(api, caller, row.Q);
        }

        var recording = new Recording("protocol-assistant@v1", "hand-written", model.Turns);
        await File.WriteAllTextAsync(path!, JsonSerializer.Serialize(recording, ReplayKey.Json) + "\n", Cancel);
    }

    private ApiFactory Api(IChatClient? model) => env.Create(
        new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" },
        services: services =>
        {
            if (model is not null)
            {
                services.RemoveAllKeyed<IChatClient>(AiGateway.ClientKey);
                services.AddKeyedSingleton(AiGateway.ClientKey, model);
            }
        });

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

    [GeneratedRegex(@"<<<source S(?<n>\d)>>>\n[^\n]*\n(?<body>[\s\S]*?)\n<<<end S\k<n>>>>")]
    private static partial Regex Source();

    /// <summary>Answers by rule from the eval set's gold ids and records each turn as the replay client will key it.</summary>
    private sealed class GoldModel : IChatClient
    {
        public List<RecordedTurn> Turns { get; } = [];

        public EvalQuestion Row { get; set; } = null!;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var conversation = messages.Where(m => m.Role != ChatRole.System).Select(m => new RecordedMessage(m.Role.Value, m.Text)).ToList();
            var sent = conversation[0].Text;
            var row = Row;
            var gold = Source().Matches(sent)
                .Select(m => (Label: "S" + m.Groups["n"].Value, Body: m.Groups["body"].Value))
                .FirstOrDefault(s => row.Gold!.Any(id => ProtocolGuard.NormaliseQuote(s.Body)
                    .Contains(ProtocolGuard.NormaliseQuote(ProtocolCorpus.Embedded.ById[id].Body), StringComparison.Ordinal)));

            string answer;
            if (gold.Label is null)
            {
                answer = """{"kind":"not_found","answer":"","citations":[]}""";
            }
            else
            {
                var line = gold.Body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => ProtocolGuard.NormaliseQuote(l).Length >= 20) ?? gold.Body.Trim();
                var quote = line.Length > 120 ? line[..line.LastIndexOf(' ', 120)] : line;
                answer = JsonSerializer.Serialize(new
                {
                    kind = "answer",
                    answer = "The quoted section answers this. Read it in full on the printed copy if in doubt.",
                    citations = new[] { new { source = gold.Label, quote } },
                });
            }

            Turns.Add(new RecordedTurn(conversation, answer, 0, 0));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)) { ModelId = "hand-written" });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
