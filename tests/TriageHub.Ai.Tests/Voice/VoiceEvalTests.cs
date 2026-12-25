using System.Text.Json;
using Microsoft.Extensions.AI;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Ai.Voice;

namespace TriageHub.Ai.Tests.Voice;

/// <summary>
/// The eval of voice entry (ADR 0048): the sentences of <c>voice-eval-set.json</c> through the same path as the server call.
/// A value is right, wrong (another number, or a sign that has no reading in the sentence) or missing. Wrong is the one that
/// must stay at zero. docs/evals/voice-vitals.md has the scores.
/// </summary>
public sealed class VoiceEvalTests(ITestOutputHelper output)
{
    // A run with a model: VOICE_EVAL_COMMAND = tools/ai-eval/ask-model.sh, VOICE_EVAL_IDS = sets or ids ("dev" or "K01,M02"),
    // VOICE_EVAL_RECORD = the folder for the answers. The file in Voice/recordings is what CI replays.
    private const string CommandVariable = "VOICE_EVAL_COMMAND";
    private const string IdsVariable = "VOICE_EVAL_IDS";
    private const string RecordVariable = "VOICE_EVAL_RECORD";
    private const string ModelName = "deepseek/deepseek-v4.1-flash";

    private static readonly AiCaller Nurse = new(Guid.NewGuid(), Guid.NewGuid());

    private static readonly Sentence[] Sentences = JsonSerializer.Deserialize<EvalSet>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Voice", "voice-eval-set.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Cases;

    [Fact]
    public void Ids_are_unique_and_no_sentence_is_in_both_sets()
    {
        Assert.Equal(Sentences.Length, Sentences.Select(s => s.Id).Distinct().Count());
        Assert.Equal(Sentences.Length, Sentences.Select(s => s.Transcript).Distinct().Count());
    }

    [Fact]
    public void The_rules_alone_give_no_wrong_value()
    {
        var scores = Pick("dev").Select(s => Rate(s, VoiceEndpoints.Reply(s.Transcript, Fallback))).ToList();

        Report("rules alone", scores);
        Assert.Empty(scores.Where(s => s.Wrong.Count > 0 || s.NotMarked.Count > 0).Select(s => s.Sentence.Id));
    }

    /// <summary>The totals of docs/evals/voice-vitals.md for the reader that the product uses.</summary>
    [Theory]
    [InlineData("dev", "50 sentences, right 103, wrong 0, missing 4")]
    [InlineData("heldout", "50 sentences, right 97, wrong 0, missing 12")]
    public void The_rules_alone_score_as_published(string set, string expected) =>
        Assert.Equal(expected, Line([.. Pick(set).Select(s => Rate(s, VoiceEndpoints.Reply(s.Transcript, Fallback)))]));

    [Fact]
    public async Task A_model_with_the_checks_gives_no_wrong_value()
    {
        var command = Environment.GetEnvironmentVariable(CommandVariable);
        Assert.SkipWhen(command is null, $"set {CommandVariable} to ask a real model");
        using var model = new CommandModel(command!);
        var folder = Environment.GetEnvironmentVariable(RecordVariable) ?? throw new InvalidOperationException($"set {RecordVariable} to a folder");
        using var recorder = new RecordingChatClient(model, PromptCatalog.Embedded, folder, ModelName);
        var withChecks = await AskAsync(recorder, Pick(Environment.GetEnvironmentVariable(IdsVariable) ?? "dev"), () => model.Fault);
        output.WriteLine($"model turns: {model.Turns}");
        Assert.True(model.Fault is null, $"The run stopped after {withChecks.Count} sentences: {model.Fault}");
        Assert.Empty(withChecks.Where(s => s.Wrong.Count > 0).Select(s => s.Sentence.Id));
    }

    [Fact]
    public async Task The_recorded_answers_of_the_model_give_no_wrong_value()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Voice", "recordings", "voice-vitals@v2.json");
        Assert.SkipUnless(File.Exists(file), "no model has been recorded yet");
        var recording = JsonSerializer.Deserialize<Recording>(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), ReplayKey.Json)!;
        using var replay = new ReplayChatClient(PromptCatalog.Embedded, [recording]);

        var scores = await AskAsync(replay, Sentences, () => null);

        // The totals of docs/evals/voice-vitals.md, both sets.
        Assert.Equal("100 sentences, right 194, wrong 0, missing 22", Line(scores));
        Assert.Empty(scores.Where(s => s.Wrong.Count > 0).Select(s => s.Sentence.Id));
    }

    private async Task<List<Score>> AskAsync(IChatClient client, IEnumerable<Sentence> sentences, Func<string?> fault)
    {
        var gateway = GatewayTests.Gateway(client);
        List<Score> raw = [], withChecks = [];
        foreach (var s in sentences)
        {
            var result = await gateway.SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, s.Transcript, Nurse), TestContext.Current.CancellationToken);
            if (fault() is not null)
            {
                break;
            }

            // What the model says by itself, to see what the checks are worth.
            if (result.Outcome == AiOutcome.Suggested)
            {
                raw.Add(Rate(s, new VoiceReply(Guid.Empty, "read", "model", [.. result.Fields!.Select(f => new VoiceValue(f.Key, f.Value!["value"]!.ToString(), null, "", null, null))], [])));
            }
            else
            {
                output.WriteLine($"{s.Id}: no usable answer ({result.Failure})");
            }

            withChecks.Add(Rate(s, VoiceEndpoints.Reply(s.Transcript, result)));
        }

        Report("model without the checks", raw);
        Report("model with the checks", withChecks);
        Report("rules alone, the same sentences", [.. withChecks.Select(s => Rate(s.Sentence, VoiceEndpoints.Reply(s.Sentence.Transcript, Fallback)))]);
        return withChecks;
    }

    private static AiResult Fallback { get; } = new(Guid.Empty, AiFeatures.VoiceVitals, AiOutcome.Fallback, null, null, null);

    private static IEnumerable<Sentence> Pick(string wanted) => Sentences.Where(s => wanted.Split(',') is var w && (w.Contains(s.Id) || w.Contains(s.Set)));

    private static Score Rate(Sentence s, VoiceReply reply)
    {
        var shown = reply.Values.ToDictionary(v => v.Sign);
        return new Score(s,
            [.. s.Expected.Where(e => shown.TryGetValue(e.Key, out var v) && Same(v.Value, e.Value)).Select(e => e.Key)],
            [.. shown.Values.Where(v => !s.Expected.TryGetValue(v.Sign, out var e) || !Same(v.Value, e)).Select(v => $"{v.Sign}={v.Value}")],
            [.. s.Expected.Keys.Where(k => !shown.ContainsKey(k)).Select(k => $"{k}:{reply.Refused.FirstOrDefault(r => r.Sign == k)?.Problem ?? "nothing"}")],
            [.. (s.Alike ?? []).Where(a => shown.TryGetValue(a, out var v) && v.Note != "sounds_alike")]);
    }

    private static bool Same(string a, string b) =>
        decimal.TryParse(a, System.Globalization.CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, System.Globalization.CultureInfo.InvariantCulture, out var y) ? x == y : a == b;

    private void Report(string reader, IReadOnlyList<Score> scores)
    {
        output.WriteLine($"== {reader}: {Line(scores)}");
        foreach (var kind in scores.GroupBy(s => s.Sentence.Kind))
        {
            output.WriteLine($"   {kind.Key}: {Line([.. kind])}");
        }

        foreach (var s in scores.Where(s => s.Wrong.Count + s.Missing.Count + s.NotMarked.Count > 0))
        {
            output.WriteLine($"   {s.Sentence.Id} wrong[{string.Join(' ', s.Wrong)}] missing[{string.Join(' ', s.Missing)}] unmarked[{string.Join(' ', s.NotMarked)}] {s.Sentence.Transcript}");
        }
    }

    private static string Line(IReadOnlyList<Score> scores) =>
        $"{scores.Count} sentences, right {scores.Sum(s => s.Right.Count)}, wrong {scores.Sum(s => s.Wrong.Count)}, missing {scores.Sum(s => s.Missing.Count)}";

    private sealed record EvalSet(Sentence[] Cases);

    /// <param name="Expected">The readings of this patient now. A sign that is named but must stay empty is not here.</param>
    /// <param name="Alike">Signs whose number sounds like another one: the reply must carry the mark.</param>
    private sealed record Sentence(string Id, string Set, string Kind, string Transcript, Dictionary<string, string> Expected, string[]? Alike);

    private sealed record Score(Sentence Sentence, IReadOnlyList<string> Right, IReadOnlyList<string> Wrong, IReadOnlyList<string> Missing, IReadOnlyList<string> NotMarked);
}
