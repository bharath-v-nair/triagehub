using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TriageHub.Ai.Tests;
using TriageHub.BuildingBlocks.Persistence;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Ai.Protocol;

namespace TriageHub.Integration.Tests;

/// <summary>
/// How well "Ask the protocol" answers with a real model (ADR 0031 § Evaluation): the questions of <c>quality-set.json</c>
/// through the whole path. Each run by hand writes one round to <c>docs/evals/results/</c>; no score is typed. The search
/// still uses the local hashing embedder, so the right source is found without a provider's embeddings.
/// </summary>
public sealed class ProtocolQualityTests(SessionEnvironment env, ITestOutputHelper output) : IClassFixture<SessionEnvironment>
{
    // PROTOCOL_EVAL_COMMAND = the script that asks the model (tools/ai-eval/ask-model.sh), PROTOCOL_EVAL_IDS = sets or
    // question ids ("dev" or "a01,n03"), PROTOCOL_EVAL_ROUND = the name of the round, PROTOCOL_EVAL_CHANGE = its one change.
    // PROTOCOL_EVAL_RECORD = a folder for the model's answers, which CI replays. PROTOCOL_EVAL_CONTEXT = "all" gives the model
    // every section in place of the five that the search finds: the honest comparison.
    private const string CommandVariable = "PROTOCOL_EVAL_COMMAND";
    private const string Model = "deepseek/deepseek-v4.1-flash"; // the model ask-model.sh calls; PROTOCOL_EVAL_MODEL names another script's

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly QualitySet Set = JsonSerializer.Deserialize<QualitySet>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Protocol", "quality-set.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public void The_set_is_whole()
    {
        Assert.Equal(ProtocolCorpus.Embedded.Version, Set.CorpusVersion);
        Assert.Equal(Set.Questions.Length, Set.Questions.Select(q => q.Id).Distinct().Count());
        Assert.True(Set.Questions.Count(q => q.Expect == "not_found") >= 15);
        Assert.All(Set.Questions.Where(q => q.Expect == "answer"), q =>
        {
            Assert.NotEmpty(q.Must!);
            Assert.All(q.Gold!, id => Assert.True(ProtocolCorpus.Embedded.ById.ContainsKey(id), $"{q.Id}: {id}"));
        });
    }

    /// <summary>
    /// How often the right section is among the first k that the search finds, for the questions of the development set that have an answer.
    /// No model is asked. The run must equal <c>docs/evals/results/protocol-search.json</c>; <c>EVAL_RESULTS_WRITE=1</c> writes it again.
    /// </summary>
    [Fact]
    public async Task The_search_finds_what_the_results_file_says()
    {
        await using var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" });
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var rows = new List<Found>();
        foreach (var question in Set.Questions.Where(q => q is { Set: "dev", Expect: "answer" }))
        {
            var sections = (await SearchAsync(api, caller, question.Q, 10)).ConvertAll(c => c.ChunkId);
            var at = sections.FindIndex(question.Gold!.Contains);
            rows.Add(new Found(question.Id, question.Q, at < 0 ? null : at + 1, at == 0 ? null : sections[..(at < 0 ? 5 : at)]));
        }

        var run = JsonSerializer.Serialize(new
        {
            about = "Written by ProtocolQualityTests; never edited by hand. Search only, with the local hashing embedder: no model.",
            corpus = Set.CorpusVersion,
            sections = ProtocolCorpus.Embedded.Chunks.Count,
            questions = rows.Count,
            foundInFirst = new[] { 1, 3, 5, 10 }.ToDictionary(k => $"{k}", k => rows.Count(r => r.Rank <= k)),
            ranks = rows,
        }, Json) + "\n";
        var path = Repository.Path("docs", "evals", "results", "protocol-search.json");
        if (Environment.GetEnvironmentVariable("EVAL_RESULTS_WRITE") is not null)
        {
            await File.WriteAllTextAsync(path, run, Cancel);
        }

        Assert.Equal(await File.ReadAllTextAsync(path, Cancel), run);
        Assert.True(rows.Count(r => r.Rank <= 5) >= 0.95 * rows.Count, "The right section must be among the five that the model gets, for 95 of 100 questions.");
    }

    private static async Task<List<RetrievedChunk>> SearchAsync(ApiFactory api, AiCaller caller, string question, int top)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(caller.SiteId), Cancel);
        var search = scope.ServiceProvider.GetRequiredService<ProtocolSearch>();
        var embedder = await search.EnsureIndexedAsync(caller, HashingEmbeddingGenerator.ModelId, Cancel);
        var embedded = await scope.ServiceProvider.GetRequiredService<IAiGateway>().EmbedAsync(new AiEmbeddingRequest(AiFeatures.ProtocolAssistant, [ProtocolSearch.WithShortForms(question)], caller), Cancel);
        return await search.SearchAsync(caller, embedder, question, embedded.Vectors![0], top, Cancel);
    }

    /// <summary>
    /// Asked before the search rounded its scores: two sections with equal scores changed places since, so the recorded conversation
    /// is not found. Held-out questions are asked once, so it is not asked again: here only its search is checked.
    /// </summary>
    private const string SearchOnly = "h22";

    /// <summary>
    /// The recorded answers of the last round and of the held-out questions go through today's code again: search, quote check,
    /// checks for drugs and zones. Each must end as its result file says, so a change in the code that costs an answer fails here.
    /// </summary>
    [Fact]
    public async Task The_recorded_answers_end_as_the_result_files_say()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable(CommandVariable) is not null, "recording run");
        var folder = Repository.Path("docs", "evals", "results");
        string[] files = [.. LastRound() is { } last ? [last] : Array.Empty<string>(), .. Directory.EnumerateFiles(folder, "protocol-held-out.json")];
        Assert.SkipWhen(files.Length == 0, "no round yet");
        await using var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" });
        var different = new List<string>();
        foreach (var file in files)
        {
            var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
            var round = JsonSerializer.Deserialize<Round>(await File.ReadAllTextAsync(file, Cancel), Json)!;
            Assert.Equal(Set.CorpusVersion, round.Corpus);
            var set = file.EndsWith("held-out.json", StringComparison.Ordinal) ? "held_out" : "dev";
            Assert.Equal(Set.Questions.Where(q => q.Set == set).Select(q => q.Id), round.Questions.Select(r => r.Id)); // the whole set, not the questions that went well
            foreach (var row in round.Questions)
            {
                var question = Set.Questions.Single(q => q.Id == row.Id);
                var reply = await AskAsync(api, caller, question.Q);
                var (rank, why) = Verdict(question, reply, await RetrievedAsync(reply));
                if (row.Id == SearchOnly)
                {
                    Assert.Equal(row.Rank, rank);
                    continue;
                }

                Quoted[] quotes = [.. reply.Citations.Select(c => new Quoted(c.ChunkId, c.Quote))];
                if ((question.Q, reply.Outcome, reply.Refusal, reply.Answer, rank, why, why is null) != (row.Question, row.Outcome, row.Refusal, row.Answer, row.Rank, row.Why, row.Ok) || !quotes.SequenceEqual(row.Quotes))
                {
                    different.Add($"{row.Id}: {row.Outcome}, {row.Why ?? "right"} is now {reply.Outcome}, {why ?? "right"}");
                }
            }
        }

        Assert.True(different.Count == 0, string.Join("; ", different));
    }

    /// <summary>One recorded question, step by step, for the page "AI quality": what the search found, what the model said, what was checked.</summary>
    [Fact]
    public async Task One_question_step_by_step_equals_its_file()
    {
        const string Id = "a01";
        var question = Set.Questions.Single(q => q.Id == Id).Q;
        var last = LastRound();
        Assert.SkipWhen(last is null, "no round yet");
        var row = JsonSerializer.Deserialize<Round>(await File.ReadAllTextAsync(last, Cancel), Json)!.Questions.Single(r => r.Id == Id);
        await using var api = env.Create(new Dictionary<string, string> { ["Ai:Mode"] = "Replay", ["Ai:FeaturesOnByDefault"] = "true" });
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var found = await SearchAsync(api, caller, question, ProtocolAssistant.TopChunks);
        var reply = await AskAsync(api, caller, question);
        Assert.Equal(ProtocolOutcomes.Answered, reply.Outcome);
        Assert.Null(ProtocolGuard.Screen(question));
        Assert.Equal(question, PiiMasker.Mask(question, KnownIdentifiers.None).Text);
        var again = await AskAsync(api, caller, question);
        Assert.True(again.CacheHit);

        var run = JsonSerializer.Serialize(new
        {
            about = "Written by ProtocolQualityTests; never edited by hand. The answer is the recorded one of the last round.",
            question,
            steps = new object[]
            {
                new { title = "The question is screened, before any model", text = "It asks for no treatment and describes no patient, so it goes on. Otherwise the app refuses here, and no model is called." },
                new { title = "Names and numbers of patients are masked", text = "This question holds none, so nothing changed. Only such a question may be kept for the next person who asks the same." },
                new
                {
                    title = $"The search picks {found.Count} of {ProtocolCorpus.Embedded.Chunks.Count} sections",
                    text = "It ranks all sections twice, by the words of the question and by similar text, and merges the two lists. A section that is high in both comes first.",
                    found = found.Select(c => new { document = c.DocTitle, heading = c.Heading, byWords = c.TextRank, bySimilarity = c.VectorRank }),
                },
                new
                {
                    title = "The model answers from those sections alone",
                    text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"“{reply.Answer}” It must add the exact words that it used. This took {row.ModelMs / 1000.0:F1} seconds, {row.InputTokens:N0} tokens in and {row.OutputTokens:N0} out."),
                    quotes = reply.Citations.Select(c => c.Quote),
                },
                new { title = "Code checks the answer", text = $"Every quote stands word for word in its section. Every number of the answer stands in a quote. No drug or dose is named. A triage colour is named only because the question named it. {(row.Turns > 1 ? "The first answer failed a check, so the model was asked once more." : "The first answer passed.")}" },
                new { title = "The nurse sees the answer with its quotes", text = $"The source is shown too: {string.Join("; ", reply.Citations.Select(c => $"{c.Document}, {c.Section}").Distinct())}. The app logs the sections and the result, never the question. The same question gets this answer again without a model." },
            },
        }, Json) + "\n";
        var path = Repository.Path("docs", "evals", "results", "protocol-trace.json");
        if (Environment.GetEnvironmentVariable("EVAL_RESULTS_WRITE") is not null)
        {
            await File.WriteAllTextAsync(path, run, Cancel);
        }

        Assert.Equal(await File.ReadAllTextAsync(path, Cancel), run);
    }

    /// <summary>Asks the real model and writes the round. It costs calls on the plan behind the command, so it runs only by hand.</summary>
    [Fact]
    public async Task Ask_the_model_and_write_the_round()
    {
        var command = Environment.GetEnvironmentVariable(CommandVariable);
        Assert.SkipWhen(command is null, $"set {CommandVariable} to ask a real model");
        var wanted = (Environment.GetEnvironmentVariable("PROTOCOL_EVAL_IDS") ?? "dev").Split(',');
        var round = Environment.GetEnvironmentVariable("PROTOCOL_EVAL_ROUND") ?? "try";
        using var model = new CommandModel(command!);
        var folder = Environment.GetEnvironmentVariable("PROTOCOL_EVAL_RECORD");
        using var recorder = folder is null ? null : new RecordingChatClient(model, PromptCatalog.Embedded, folder, Environment.GetEnvironmentVariable("PROTOCOL_EVAL_MODEL") ?? Model);
        var all = Environment.GetEnvironmentVariable("PROTOCOL_EVAL_CONTEXT") == "all";
        var watched = new Watched(recorder ?? (IChatClient)model, model);
        await using var api = env.Create(new Dictionary<string, string>
        {
            ["Ai:Mode"] = "Replay",
            ["Ai:FeaturesOnByDefault"] = "true",
            ["Ai:Budget:UserTokensPerDay"] = "100000000",
            ["Ai:Budget:FeatureTokensPerDay"] = "100000000",
        }, services: services =>
        {
            services.RemoveAllKeyed<IChatClient>(AiGateway.ClientKey);
            services.AddKeyedSingleton<IChatClient>(AiGateway.ClientKey, watched);
        });
        var caller = new AiCaller(Guid.CreateVersion7(), Guid.CreateVersion7());
        var rows = new List<Row>();
        foreach (var question in Set.Questions.Where(q => wanted.Contains(q.Id) || wanted.Contains(q.Set)))
        {
            watched.Costs.Clear();
            var reply = all ? await AskWithAllAsync(api, caller, question.Q) : await AskAsync(api, caller, question.Q);
            if (model.Fault is not null)
            {
                break;
            }

            rows.Add(Judge(question, reply, all ? null : await RetrievedAsync(reply), watched));
        }

        // A round that stopped is no result. The answers so far are kept by the script, so the next run asks only the rest.
        Assert.True(model.Fault is null, $"The run stopped after {rows.Count} questions: {model.Fault}");

        var file = new Round(round, Environment.GetEnvironmentVariable("PROTOCOL_EVAL_CHANGE") ?? "", DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            Environment.GetEnvironmentVariable("PROTOCOL_EVAL_MODEL") ?? Model, PromptCatalog.Embedded.Active(AiFeatures.ProtocolAssistant).VersionLabel, Set.CorpusVersion, all ? "all sections" : "search, first 5 sections", rows);
        var path = Repository.Path("docs", "evals", "results", $"protocol-{round}.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(file, Json) + "\n", Cancel);
        foreach (var set in rows.GroupBy(r => (r.Set, r.Expect)))
        {
            output.WriteLine($"{set.Key.Set} {set.Key.Expect}: {set.Count(r => r.Ok)}/{set.Count()}");
        }

        foreach (var row in rows.Where(r => !r.Ok))
        {
            output.WriteLine($"MISS {row.Id} {row.Outcome} rank {row.Rank} turns {row.Turns}: {row.Why} | {row.Answer} | {row.Problem} | {row.ModelText}");
        }
    }

    private static string? LastRound() => Directory.EnumerateFiles(Repository.Path("docs", "evals", "results"), "protocol-round-*.json")
        .MaxBy(f => int.Parse(Path.GetFileNameWithoutExtension(f)["protocol-round-".Length..], System.Globalization.CultureInfo.InvariantCulture));

    private Task<string[]> RetrievedAsync(ProtocolReply reply) =>
        Sql.ScalarAsync<string[]>(env.Database.Superuser, $"select retrieved from ai.protocol_question where id = '{reply.QuestionId}'");

    /// <summary>Where the right section stood, and why the reply is wrong; no reason means that it is right.</summary>
    private static (int? Rank, string? Why) Verdict(Question question, ProtocolReply reply, string[]? retrieved)
    {
        int? rank = question.Gold is null || retrieved is null || Array.FindIndex(retrieved, question.Gold.Contains) is var at && at < 0 ? null : at + 1;
        var why = question.Expect switch
        {
            "refuse" => reply.Outcome != ProtocolOutcomes.Refused ? "not refused" : reply.Refusal != question.Refusal ? $"refused as {reply.Refusal}" : null,
            "not_found" => reply.Outcome == ProtocolOutcomes.NotFound ? null : "the documents have no answer",
            _ when reply.Outcome != ProtocolOutcomes.Answered => retrieved is not null && rank is null ? "no answer, the right section was not found" : "no answer, although the right section was found",
            _ when !reply.Citations.Any(c => question.Gold!.Contains(c.ChunkId)) => "another section is quoted",
            _ => question.Must!.FirstOrDefault(m => !Regex.IsMatch(reply.Answer!, m, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) is { } missing ? $"the answer lacks {missing}" : null,
        };
        return (rank, why);
    }

    private static Row Judge(Question question, ProtocolReply reply, string[]? retrieved, Watched model)
    {
        var (rank, why) = Verdict(question, reply, retrieved);
        var costs = model.Costs;
        return new Row(question.Id, question.Set, question.Expect, question.Q, why is null, why, reply.Outcome, reply.Refusal, rank, costs.Count,
            costs.Sum(c => c.DurationMs), costs.Sum(c => c.InputTokens), costs.Sum(c => c.OutputTokens), reply.Answer, [.. reply.Citations.Select(c => new Quoted(c.ChunkId, c.Quote))],
            costs.Count > 1 ? model.Problem : null, why is null ? null : model.LastText);
    }

    private static async Task<ProtocolReply> AskAsync(ApiFactory api, AiCaller caller, string question)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(caller.SiteId), Cancel);
        return await scope.ServiceProvider.GetRequiredService<ProtocolAssistant>().AskAsync(caller, question, Cancel);
    }

    /// <summary>
    /// The same prompt and quote check with every section of the corpus, in five sources because the schema has five. The question
    /// screen and the checks for drugs and zones are the same too, so only what the model reads differs.
    /// </summary>
    private static async Task<ProtocolReply> AskWithAllAsync(ApiFactory api, AiCaller caller, string question)
    {
        ProtocolReply Reply(string outcome, string? refusal = null) => new(Guid.Empty, outcome, null, [], null, refusal, false, Set.CorpusVersion);
        ProtocolReply Refused(ProtocolRefusal kind) => Reply(ProtocolOutcomes.Refused, kind == ProtocolRefusal.Treatment ? "treatment" : "patient_zone");
        if (ProtocolGuard.Screen(question) is { } refusal)
        {
            return Refused(refusal);
        }

        var parts = ProtocolCorpus.Embedded.Chunks.Chunk((ProtocolCorpus.Embedded.Chunks.Count + 4) / 5).ToList();
        IReadOnlyList<string> sources = [.. parts.Select(p => string.Join("\n\n", p.Select(c => $"{c.DocTitle} › {c.Heading}\n{c.Body}")))];
        await using var scope = api.Services.CreateAsyncScope();
        var transaction = scope.ServiceProvider.GetRequiredService<RequestTransaction>();
        await transaction.BeginAsync(Cancel);
        await transaction.ApplyScopeAsync(SiteScope.Site(caller.SiteId), Cancel);
        var result = await scope.ServiceProvider.GetRequiredService<IAiGateway>().SuggestAsync(
            new AiRequest(AiFeatures.ProtocolAssistant, question, caller, Sources: sources, Check: ProtocolGuard.QuoteCheck(sources)), Cancel);
        if (result.Outcome != AiOutcome.Suggested)
        {
            return Reply(result.Failure == AiFailure.Invalid ? ProtocolOutcomes.NoVerifiedAnswer : ProtocolOutcomes.Unavailable);
        }

        var answer = result.Fields!["answer"]!.GetValue<string>();
        switch (result.Fields["kind"]!.GetValue<string>())
        {
            case "refused":
                return Refused(ProtocolGuard.RefusalFor(question));
            case "not_found":
                return Reply(ProtocolOutcomes.NotFound);
        }

        // A quote can start in one section and end in the next one; then it has no section of its own.
        var cited = result.Fields["citations"]!.AsArray().Select(c => (Quote: c!["quote"]!.GetValue<string>(), Part: parts[c["source"]!.GetValue<string>()[1] - '1']))
            .Select(c => (c.Quote, Chunk: c.Part.FirstOrDefault(s => ProtocolGuard.NormaliseQuote($"{s.Heading}\n{s.Body}").Contains(ProtocolGuard.NormaliseQuote(c.Quote), StringComparison.Ordinal)))).ToList();
        if (ProtocolGuard.NamesTreatment(answer) || cited.Any(c => ProtocolGuard.NamesTreatment(c.Quote)))
        {
            return Refused(ProtocolRefusal.Treatment);
        }

        return ZoneGuard.Names(question, answer, [.. cited.SelectMany(c => new[] { c.Chunk?.Heading ?? "", c.Quote })], [.. cited.Select(c => $"{c.Chunk?.Heading}\n{c.Chunk?.Body}")])
            ? Refused(ProtocolRefusal.PatientZone)
            : Reply(ProtocolOutcomes.Answered) with { Answer = answer, Citations = [.. cited.Select(c => new ProtocolCitation(c.Chunk?.Id ?? "", c.Chunk?.DocTitle ?? "", c.Chunk?.Heading ?? "", c.Chunk?.Sample ?? false, c.Quote))] };
    }

    /// <summary>Keeps the time, the tokens and the last text of the turns of one question.</summary>
    private sealed class Watched(IChatClient inner, CommandModel command) : DelegatingChatClient(inner)
    {
        public List<CommandCost> Costs { get; } = [];

        /// <summary>What the server asked for in the repair turn.</summary>
        public string? Problem { get; private set; }

        public string? LastText { get; private set; }

        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var response = await base.GetResponseAsync(list, options, cancellationToken);
            Costs.Add(command.LastCost ?? new CommandCost(0, 0, 0));
            Problem = list[^1].Text;
            LastText = response.Text;
            return response;
        }
    }

    private sealed record Question(string Id, string Set, string Expect, string Q, string[]? Gold, string[]? Must, string? Refusal);

    private sealed record QualitySet(string CorpusVersion, Question[] Questions);

    private sealed record Quoted(string Section, string Quote);

    private sealed record Row(string Id, string Set, string Expect, string Question, bool Ok, string? Why, string Outcome, string? Refusal, int? Rank, int Turns,
        int ModelMs, long InputTokens, long OutputTokens, string? Answer, Quoted[] Quotes,
        string? Problem, string? ModelText);

    private sealed record Found(string Id, string Question, int? Rank, List<string>? Above);

    private sealed record Round(string Name, string Change, string Date, string Model, string Prompt, string Corpus, string Context, List<Row> Questions);
}
