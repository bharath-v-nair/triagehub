using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TriageHub.Ai.Tests;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;
using TriageHub.Modules.Ai.Protocol;
using TriageHub.Modules.Paper.Internal;

namespace TriageHub.Integration.Tests;

/// <summary>
/// How well a model reads a photo of a paper form (ADR 0051): the made-up forms of <c>tools/paper-forms</c> through the gateway and
/// the reader's own checks. A run by hand writes the answers to <c>Paper/photo-eval.json</c>; CI scores that file again, so the
/// published numbers belong to today's checks. docs/evals/paper-photo.md has the scores.
/// </summary>
public sealed class PaperPhotoEvalTests(ITestOutputHelper output)
{
    // PHOTO_EVAL_COMMAND = tools/ai-eval/ask-model.sh, PHOTO_EVAL_FORMS = the folder that draw.mjs wrote,
    // PHOTO_EVAL_IDS = "clean-1,empty" for a part, PHOTO_EVAL_OUT = the file for the answers.
    private const string CommandVariable = "PHOTO_EVAL_COMMAND";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [Fact]
    public async Task Ask_the_model_and_write_the_answers()
    {
        var command = Environment.GetEnvironmentVariable(CommandVariable);
        Assert.SkipWhen(command is null, $"set {CommandVariable} to ask a real model");
        var folder = Environment.GetEnvironmentVariable("PHOTO_EVAL_FORMS")!;
        var ids = Environment.GetEnvironmentVariable("PHOTO_EVAL_IDS")?.Split(',');
        var cancel = TestContext.Current.CancellationToken;
        var forms = JsonSerializer.Deserialize<Form[]>(await File.ReadAllTextAsync(Path.Combine(folder, "forms.json"), cancel), Json)!;

        using var model = new CommandModel(command!);
        var controls = new InMemoryControls();
        var gateway = new AiGateway(
            model, new HashingEmbeddingGenerator(), PromptCatalog.Embedded,
            AiOptions.From(new ConfigurationBuilder().Build()) with { Mode = AiMode.Live, PaperPhotos = true },
            controls, controls, new UuidV7Generator(TimeProvider.System), TimeProvider.System, NullLogger<AiGateway>.Instance);
        List<Answered> answers = [];
        foreach (var form in forms.Where(f => ids is null || ids.Contains(f.Id)))
        {
            var photo = await File.ReadAllBytesAsync(Path.Combine(folder, $"{form.Id}.jpg"), cancel);
            Assert.Null(PaperPhoto.Problem(photo));
            var result = await gateway.SuggestAsync(
                new AiRequest(AiFeatures.PaperPhoto, "One form, in the photo.", new AiCaller(Guid.NewGuid(), Guid.NewGuid())) { InputLabel = "Paper form", Photo = photo }, cancel);
            if (model.Fault is not null)
            {
                break;
            }

            answers.Add(new Answered(form, result.Fields, result.Fields is null ? result.Failure.ToString() : null));
            await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("PHOTO_EVAL_OUT")!, JsonSerializer.Serialize(new Run("deepseek/deepseek-v4.1-flash", answers), Json) + "\n", cancel);
        }

        Report(answers);
        output.WriteLine($"model turns: {model.Turns}");
        Assert.True(model.Fault is null, $"The run stopped after {answers.Count} forms: {model.Fault}");
    }

    [Fact]
    public async Task The_recorded_answers_score_as_published()
    {
        var run = JsonSerializer.Deserialize<Run>(
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Paper", "photo-eval.json"), TestContext.Current.CancellationToken), Json)!;

        var total = Report(run.Answers);

        Assert.Equal(14, run.Answers.Count);
        Assert.Equal(
            "box missed without a mark 3, box right 26, box wrong 6, smudge marked 2, value right 127, value wrong 7", Line(total));
    }

    private Dictionary<string, int> Report(IReadOnlyList<Answered> answers)
    {
        var total = new Dictionary<string, int>();
        foreach (var kind in answers.GroupBy(a => a.Form.Kind))
        {
            var counts = new Dictionary<string, int>();
            foreach (var a in kind)
            {
                foreach (var (what, detail) in Rate(a))
                {
                    counts[what] = counts.GetValueOrDefault(what) + 1;
                    total[what] = total.GetValueOrDefault(what) + 1;
                    if (what is not ("value right" or "box right"))
                    {
                        output.WriteLine($"   {a.Form.Id} {what}: {detail}");
                    }
                }
            }

            output.WriteLine($"== {kind.Key}, {kind.Count()} forms: {Line(counts)}");
        }

        output.WriteLine($"== all, {answers.Count} forms, {answers.Count(a => a.Answer is null)} without an answer: {Line(total)}");
        return total;
    }

    private static string Line(Dictionary<string, int> counts) => string.Join(", ", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}"));

    /// <summary>One line per value or box that is on the paper or in the reply. "wrong" is a value that is not on the paper.</summary>
    private static IEnumerable<(string What, string Detail)> Rate(Answered a)
    {
        var reply = PaperPhoto.Reply(new AiResult(Guid.Empty, AiFeatures.PaperPhoto, a.Answer is null ? AiOutcome.Fallback : AiOutcome.Suggested, a.Answer, null, null), _ => true);
        var shown = reply.Proposals.ToDictionary(p => p.Field);
        foreach (var field in PaperPhoto.Fields)
        {
            var written = a.Form.Truth[field]?.ToString();
            var value = shown.GetValueOrDefault(field);
            if (value is not null)
            {
                var right = written is not null && Same(written, value.Value) && (value.Unit is null || value.Unit == a.Form.Truth[field + "Unit"]?.ToString());
                yield return (right ? "value right" : "value wrong", $"{field} paper={written ?? (a.Form.Unreadable?.Contains(field) == true ? "unreadable" : "blank")} read={value.Value} {value.Unit}");
            }
            else if (written is not null)
            {
                yield return (reply.Unreadable.Contains(field) ? "value left empty and marked" : "value missed without a mark", $"{field} paper={written}");
            }
            else if (a.Form.Unreadable?.Contains(field) == true)
            {
                yield return (reply.Unreadable.Contains(field) ? "smudge marked" : "smudge not marked", field);
            }
        }

        string[] ticked = [.. a.Form.Truth["ticked"]!.AsArray().Select(t => t!.GetValue<string>())];
        foreach (var box in ticked)
        {
            yield return (reply.Boxes.Contains(box) ? "box right" : reply.UnsureBoxes.Contains(box) ? "box marked as unsure" : "box missed without a mark", box);
        }

        foreach (var box in reply.Boxes.Except(ticked))
        {
            yield return ("box wrong", box);
        }
    }

    private static bool Same(string a, string b) =>
        decimal.TryParse(a, System.Globalization.CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, System.Globalization.CultureInfo.InvariantCulture, out var y) ? x == y : a == b;

    /// <param name="Truth">What is written, in the words of the answer schema; a field that is not here is blank on the paper.</param>
    private sealed record Form(string Id, string Kind, JsonObject Truth, string[]? Unreadable);

    private sealed record Answered(Form Form, JsonObject? Answer, string? Failure);

    private sealed record Run(string Model, IReadOnlyList<Answered> Answers);
}
