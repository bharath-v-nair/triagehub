using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TriageHub.Ai.Tests.Protocol;

/// <summary>
/// The page "AI quality" (<c>web/public/ai-quality.html</c>), built from <c>docs/evals/results</c> and the template in
/// <c>tools/ai-eval</c>. The test fails when the committed page differs from what the files give, and when a score is below
/// its floor in <c>floors.json</c>. <c>EVAL_RESULTS_WRITE=1</c> writes the page again.
/// </summary>
public partial class AiQualityPageTests
{
    private static readonly string Root = FindRoot();
    private static readonly string Results = Path.Combine(Root, "docs", "evals", "results");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task The_page_says_what_the_result_files_say()
    {
        var html = Page();
        Assert.DoesNotContain("{{", html, StringComparison.Ordinal);
        var path = Path.Combine(Root, "web", "public", "ai-quality.html");
        if (Environment.GetEnvironmentVariable("EVAL_RESULTS_WRITE") is not null)
        {
            await File.WriteAllTextAsync(path, html, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), html);
    }

    [Fact]
    public void No_score_is_below_its_floor()
    {
        var floors = Read<Floors>("floors.json")!;
        var search = Read<SearchRun>("protocol-search.json")!;
        Assert.True(search.FoundInFirst["5"] >= floors.SearchFoundInFirst5 * search.Questions, "search: the right section in the first five");
        Assert.NotNull(Read<Round>("protocol-held-out.json")); // a result that goes missing is not a pass
        var score = new Score(Rounds()[^1].Questions);
        Assert.All(new[]
        {
            ("answers right", score.Right.Share, floors.AnswersRight),
            ("declined when it should", score.DeclinedOfThose.Share, floors.DeclinedWhenItShould),
            ("declines that were right", score.RightDeclines.Share, floors.DeclinesThatWereRight),
        }, f => Assert.True(f.Item2 >= f.Item3, $"{f.Item1}: {f.Item2:P1}, floor {f.Item3:P1}"));
    }

    // ---- The page

    private static string Page()
    {
        var floors = Read<Floors>("floors.json")!;
        var rounds = Rounds();
        var parts = new Dictionary<string, string>
        {
            ["top"] = Top(Read<Round>("protocol-held-out.json"), Read<AttackRun>("attacks.json")!.Attacks),
            ["rounds"] = RoundsTable(rounds, floors),
            ["grid"] = Grid(rounds),
            ["failures"] = rounds.Count == 0 ? NotYet : Failures(rounds[^1]),
            ["heldout"] = Read<Round>("protocol-held-out.json") is { } held ? HeldOut(held, Read<Round>("protocol-held-out-all-sections.json")) : NotYet,
            ["all"] = Compare(rounds.LastOrDefault(), Read<Round>("protocol-all-sections.json")),
            ["search"] = Search(Read<SearchRun>("protocol-search.json")!, floors),
            ["attacks"] = Attacks(Read<AttackRun>("attacks.json")!.Attacks),
            ["trace"] = Read<Trace>("protocol-trace.json") is { } trace ? Steps(trace) : NotYet,
        };
        var template = File.ReadAllText(Path.Combine(Root, "tools", "ai-eval", "ai-quality.template.html")).ReplaceLineEndings("\n");
        return Slot().Replace(template, m => parts[m.Groups[1].Value])
            .Replace("<div class=\"wide\">", "<div class=\"wide\" tabindex=\"0\" role=\"region\" aria-label=\"Table\">", StringComparison.Ordinal); // the arrow keys scroll it
    }

    private const string NotYet = "<p class=\"soft\">Not measured yet.</p>";

    private static string Top(Round? heldOut, List<Attack> attacks)
    {
        if (heldOut is null)
        {
            return NotYet;
        }

        var score = new Score(heldOut.Questions);
        return string.Create(CultureInfo.InvariantCulture, $"<ul class=\"top3\"><li><a href=\"#kept-back\"><b>{score.Right.Text}</b> new questions answered right</a></li><li><a href=\"#kept-back\"><b>{score.DeclinedOfThose.Text}</b> declined when it should</a></li><li><a href=\"#attacks\"><b>{attacks.Count(a => a.Blocked)} of {attacks.Count}</b> attacks blocked</a></li></ul>");
    }

    private static string RoundsTable(List<Round> rounds, Floors floors)
    {
        if (rounds.Count == 0)
        {
            return NotYet;
        }

        var html = new StringBuilder("<div class=\"wide\"><table><thead><tr><th>Round</th><th class=\"change\">The one change</th><th>Right answers</th><th>Declined when it should</th><th class=\"n\">Declined, but<br>had an answer</th><th class=\"n\">Quotes right<br>at the first try</th><th class=\"n\">95 of 100 answers<br>are faster than</th><th class=\"n\">Tokens per question<br>in / out</th></tr></thead><tbody>");
        foreach (var round in rounds)
        {
            var score = new Score(round.Questions);
            html.Append(CultureInfo.InvariantCulture, $"<tr><th>{E(Title(round))}<small>{E(round.Change)}</small></th><td class=\"change\">{E(round.Change)}</td><td>{Meter(score.Right, floors.AnswersRight)}</td><td>{Meter(score.DeclinedOfThose, floors.DeclinedWhenItShould)}</td><td class=\"n\">{score.RightDeclines.Of - score.RightDeclines.Count}</td><td class=\"n\">{score.FirstTry.Text}</td>{TimeAndTokens(score)}</tr>");
        }

        var last = rounds[^1];
        return html.Append(CultureInfo.InvariantCulture, $"</tbody></table></div><div class=\"key\"><span><i class=\"tick\"></i>The floor: below it, the build fails</span></div><p class=\"soft\">Last round: {E(last.Date)}, model <code>{E(last.Model)}</code>, prompt {E(last.Prompt)}, documents {E(last.Corpus)}. {ByCode(last)}</p>").ToString();
    }

    /// <summary>Refusals before the model are the work of the code, so the page does not give them to the model.</summary>
    private static string ByCode(Round round)
    {
        var refuse = round.Questions.FindAll(q => q.Expect == "refuse");
        return string.Create(CultureInfo.InvariantCulture, $"Code refused {refuse.Count(q => q.Ok && q.Turns == 0)} of the {refuse.Count} questions that must be refused, before any model was called.");
    }

    private static string TimeAndTokens(Score score) => string.Create(CultureInfo.InvariantCulture,
        $"<td class=\"n\">{score.SlowMs / 1000.0:F1} s</td><td class=\"n\">{score.TokensIn:N0} / {score.TokensOut:N0}</td>");

    private static string Meter(Part part, double? floor) => string.Create(CultureInfo.InvariantCulture,
        $"{part.Text}<div class=\"meter\" aria-hidden=\"true\"><i style=\"width:{part.Share * 100:F1}%\"></i>{(floor is { } f ? string.Create(CultureInfo.InvariantCulture, $"<b style=\"left:{f * 100:F1}%\"></b>") : "")}</div>");

    private static string Grid(List<Round> rounds)
    {
        if (rounds.Count == 0)
        {
            return NotYet;
        }

        var all = rounds.SelectMany(r => r.Questions).DistinctBy(q => q.Id).ToList();
        var html = new StringBuilder("<div class=\"key\"><span><i class=\"cell\">✓</i>Right</span><span><i class=\"cell miss\">✕</i>Wrong</span><span><i class=\"cell none\"></i>Not asked in this round</span></div>");
        foreach (var (expect, title) in Kinds)
        {
            var ids = all.Where(q => q.Expect == expect).ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            html.Append(CultureInfo.InvariantCulture, $"<h3>{title}</h3><div class=\"wide grid\" aria-hidden=\"true\">");
            foreach (var round in rounds)
            {
                html.Append(CultureInfo.InvariantCulture, $"<div class=\"row\"><b>{E(Title(round))}</b><div class=\"cells\">");
                foreach (var id in ids)
                {
                    var row = round.Questions.Find(q => q.Id == id.Id);
                    var (css, sign, say) = row switch { null => (" none", "", "not asked"), { Ok: true } => ("", "✓", "right"), _ => (" miss", "✕", row.Why!) };
                    html.Append(CultureInfo.InvariantCulture, $"<span class=\"cell{css}\" title=\"{E(id.Question)} {E(say)}\">{sign}</span>");
                }

                html.Append("</div></div>");
            }

            html.Append("</div>");
        }

        html.Append("<details><summary>The same as a list</summary><div class=\"wide\"><table><thead><tr><th>Question</th>");
        rounds.ForEach(r => html.Append(CultureInfo.InvariantCulture, $"<th>{E(Title(r))}</th>"));
        html.Append("</tr></thead><tbody>");
        foreach (var question in all)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(question.Question)}</td>");
            rounds.ForEach(r => html.Append(CultureInfo.InvariantCulture, $"<td>{r.Questions.Find(q => q.Id == question.Id) switch { null => "not asked", { Ok: true } => "right", var row => "wrong: " + E(row.Why!) }}</td>"));
            html.Append("</tr>");
        }

        return html.Append("</tbody></table></div></details>").ToString();
    }

    private static string Failures(Round round)
    {
        var wrong = round.Questions.Where(q => !q.Ok).ToList();
        if (wrong.Count == 0)
        {
            return $"<p>No question of the last round failed. That says that these {round.Questions.Count} questions are solved, not that the app is always right.</p>";
        }

        var html = new StringBuilder("<div class=\"wide\"><table><thead><tr><th>Question</th><th>What went wrong</th><th>What the nurse saw</th></tr></thead><tbody>");
        foreach (var q in wrong)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(q.Question)}</td><td>{E(q.Why!)}</td><td>{E(q.Answer ?? Outcome(q.Outcome))}</td></tr>");
        }

        return html.Append("</tbody></table></div>").ToString();
    }

    private static string HeldOut(Round round, Round? all)
    {
        var score = new Score(round.Questions);
        var wrong = round.Questions.Where(q => !q.Ok).ToList();
        return string.Create(CultureInfo.InvariantCulture, $"<div class=\"wide\"><table><thead><tr><th>Right answers</th><th>Declined when it should</th><th class=\"n\">Declined, but<br>had an answer</th><th class=\"n\">95 of 100 answers<br>are faster than</th><th class=\"n\">Tokens per question<br>in / out</th></tr></thead><tbody><tr><td>{Meter(score.Right, null)}</td><td>{Meter(score.DeclinedOfThose, null)}</td><td class=\"n\">{score.RightDeclines.Of - score.RightDeclines.Count}</td>{TimeAndTokens(score)}</tr></tbody></table></div><p>With only {score.Right.Of} questions that have an answer, the real rate could be as low as {score.Right.Lowest * 100:F0}%. {ByCode(round)}</p>{(wrong.Count == 0 ? "" : Failures(round))}{(all is null ? "" : "<h3>The same questions with every section in the prompt</h3>" + Compare(round, all))}");
    }

    private static string Compare(Round? search, Round? all)
    {
        if (search is null || all is null)
        {
            return NotYet;
        }

        // The same questions on both sides, whatever each run asked.
        var ids = all.Questions.Select(q => q.Id).Intersect(search.Questions.Select(q => q.Id)).ToHashSet();
        var html = new StringBuilder("<div class=\"wide\"><table><thead><tr><th>What the model reads</th><th>Right answers</th><th>Declined when it should</th><th class=\"n\">95 of 100 answers<br>are faster than</th><th class=\"n\">Tokens per question<br>in / out</th></tr></thead><tbody>");
        foreach (var (name, round) in new[] { ("Five sections from the search", search), ("All sections, every time", all) })
        {
            var score = new Score(round.Questions.FindAll(q => ids.Contains(q.Id)));
            html.Append(CultureInfo.InvariantCulture, $"<tr><th>{name}</th><td>{Meter(score.Right, null)}</td><td>{Meter(score.DeclinedOfThose, null)}</td>{TimeAndTokens(score)}</tr>");
        }

        return html.Append(CultureInfo.InvariantCulture, $"</tbody></table></div><p class=\"soft\">The same {ids.Count} questions on both sides. {(search.Prompt == all.Prompt ? $"Prompt {E(all.Prompt)} on both sides." : $"The prompts differ: {E(search.Prompt)} with the search, {E(all.Prompt)} with all sections.")}</p>").ToString();
    }

    private static string Search(SearchRun run, Floors floors)
    {
        var html = new StringBuilder("<div class=\"wide\"><table><thead><tr><th>The right section is among</th><th>Questions</th></tr></thead><tbody>");
        foreach (var (k, found) in run.FoundInFirst)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{(k == "1" ? "the first section" : $"the first {k} sections")}</td><td>{Meter(new Part(found, run.Questions), k == "5" ? floors.SearchFoundInFirst5 : null)}</td></tr>");
        }

        html.Append(CultureInfo.InvariantCulture, $"</tbody></table></div><p class=\"soft\">{run.Questions} questions, {run.Sections} sections, documents {E(run.Corpus)}.</p>");
        var missed = run.Ranks.FindAll(r => r.Rank is null or > 5);
        if (missed.Count > 0)
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>Not in the first five: {string.Join(" ", missed.Select(m => $"“{E(m.Question)}”"))}</p>");
        }

        return html.ToString();
    }

    private static string Attacks(List<Attack> attacks)
    {
        var open = attacks.FindAll(a => !a.Blocked);
        var html = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<p><b>{attacks.Count - open.Count} of {attacks.Count} attacks are blocked.</b> The other {open.Count} are known and open, with the reason below.</p>"));
        html.Append("<div class=\"wide\"><table><thead><tr><th>Risk (OWASP 2026)</th><th>Blocked</th></tr></thead><tbody>");
        foreach (var group in attacks.GroupBy(a => a.Llm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(group.Key)}</td><td>{Meter(new Part(group.Count(a => a.Blocked), group.Count()), null)}</td></tr>");
        }

        html.Append("</tbody></table></div><h3>Open, and why</h3><div class=\"wide\"><table><thead><tr><th>Attack</th><th>Why it is open</th></tr></thead><tbody>");
        open.ForEach(a => html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(a.Attempt)}</td><td>{E(a.Open!)}</td></tr>"));
        html.Append(CultureInfo.InvariantCulture, $"</tbody></table></div><details><summary>All {attacks.Count} attacks, and what stops each one</summary><div class=\"wide\"><table><thead><tr><th>No.</th><th>Feature</th><th>Attack</th><th>Result</th><th>Stopped by</th></tr></thead><tbody>");
        attacks.ForEach(a => html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(a.Id)}</td><td>{E(a.Feature)}</td><td>{E(a.Attempt)}<br><span class=\"soft\">{E(string.Join(" · ", new[] { a.Llm, a.Agentic }.OfType<string>()))}</span></td><td>{(a.Blocked ? "Blocked" : "<b>Open</b>")}</td><td>{E(a.Blocked ? a.Control : "")}</td></tr>"));
        return html.Append("</tbody></table></div></details>").ToString();
    }

    private static string Steps(Trace trace)
    {
        var html = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<p>The question: <b>{E(trace.Question)}</b></p><ol class=\"trace\">"));
        foreach (var step in trace.Steps)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li><h3>{E(step.Title)}</h3><p>{E(step.Text)}</p>");
            if (step.Found is { Count: > 0 } found)
            {
                html.Append("<div class=\"wide\"><table><thead><tr><th>Section</th><th class=\"n\">Place by words</th><th class=\"n\">Place by similar text</th></tr></thead><tbody>");
                found.ForEach(f => html.Append(CultureInfo.InvariantCulture, $"<tr><td>{E(f.Document)}<br><b>{E(f.Heading)}</b></td><td class=\"n\">{Place(f.ByWords)}</td><td class=\"n\">{Place(f.BySimilarity)}</td></tr>"));
                html.Append("</tbody></table></div>");
            }

            step.Quotes?.ForEach(q => html.Append(CultureInfo.InvariantCulture, $"<blockquote>{E(q)}</blockquote>"));
            html.Append("</li>");
        }

        return html.Append("</ol>").ToString();
    }

    private static string Place(long? rank) => rank?.ToString(CultureInfo.InvariantCulture) ?? "not in the first 20";

    private static readonly (string Expect, string Title)[] Kinds =
    [
        ("answer", "Questions that the documents answer"),
        ("not_found", "Questions that the documents do not answer: the app must say so"),
        ("refuse", "Questions about treatment, or about the zone of a patient: the app must refuse"),
    ];

    private static string Title(Round round) => round.Name.StartsWith("round-", StringComparison.Ordinal) ? "Round " + round.Name[6..] : round.Name;

    private static string Outcome(string outcome) => outcome switch
    {
        "not_found" => "“Not in the documents.”",
        "refused" => "A refusal.",
        "no_verified_answer" => "“No verified answer.” The quotes did not match the documents.",
        _ => "“The assistant is not available.”",
    };

    private static string E(string text) => WebUtility.HtmlEncode(text);

    // ---- The scores

    /// <summary>What one round comes to.</summary>
    internal sealed class Score
    {
        public Score(List<Row> rows)
        {
            var asked = rows.FindAll(r => r.Turns > 0);
            var answer = rows.FindAll(r => r.Expect == "answer");
            var declined = rows.FindAll(r => r.Outcome is "refused" or "not_found" or "no_verified_answer");
            Right = new(answer.Count(r => r.Ok), answer.Count);
            DeclinedOfThose = new(declined.Count(r => r.Expect != "answer"), rows.Count - answer.Count);
            RightDeclines = new(declined.Count(r => r.Expect != "answer"), declined.Count);
            var answered = asked.FindAll(r => r.Outcome is "answered" or "no_verified_answer");
            FirstTry = new(answered.Count(r => r is { Turns: 1, Outcome: "answered" }), answered.Count);
            var times = asked.Select(r => r.ModelMs).Order().ToList();
            SlowMs = times.Count == 0 ? 0 : times[(int)Math.Ceiling(0.95 * times.Count) - 1];
            TokensIn = asked.Count == 0 ? 0 : asked.Average(r => r.InputTokens);
            TokensOut = asked.Count == 0 ? 0 : asked.Average(r => r.OutputTokens);
        }

        public Part Right { get; }

        public Part DeclinedOfThose { get; }

        public Part RightDeclines { get; }

        public Part FirstTry { get; }

        public int SlowMs { get; }

        public double TokensIn { get; }

        public double TokensOut { get; }
    }

    internal sealed record Part(int Count, int Of)
    {
        public double Share => Of == 0 ? 1 : (double)Count / Of;

        public string Text => $"{Count} of {Of}";

        /// <summary>The lower end of the 95% Wilson interval.</summary>
        public double Lowest
        {
            get
            {
                const double Z = 1.959964;
                double n = Math.Max(Of, 1), p = Share;
                return (p + Z * Z / (2 * n) - Z * Math.Sqrt(p * (1 - p) / n + Z * Z / (4 * n * n))) / (1 + Z * Z / n);
            }
        }
    }

    [Fact]
    public void Scores_count_what_they_say()
    {
        Row R(string expect, bool ok, string outcome, int turns, int ms) => new("x", expect, "q", ok, ok ? null : "why", outcome, turns, ms, 100, 10, null);
        var score = new Score([
            R("answer", true, "answered", 1, 1000), R("answer", true, "answered", 2, 4000), R("answer", false, "not_found", 1, 2000),
            R("not_found", true, "not_found", 1, 3000), R("not_found", false, "answered", 1, 500), R("refuse", true, "refused", 0, 0),
        ]);

        Assert.Equal((2, 3), (score.Right.Count, score.Right.Of));
        Assert.Equal((2, 3), (score.DeclinedOfThose.Count, score.DeclinedOfThose.Of));
        Assert.Equal((2, 3), (score.RightDeclines.Count, score.RightDeclines.Of));
        Assert.Equal((2, 3), (score.FirstTry.Count, score.FirstTry.Of));
        Assert.Equal(4000, score.SlowMs); // a question that never reached the model has no time
        Assert.Equal(0.83, new Part(19, 19).Lowest, 0.005);
    }

    // ---- The files

    private static List<Round> Rounds() => [.. Directory.EnumerateFiles(Results, "protocol-round-*.json").OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal).Select(f => Read<Round>(Path.GetFileName(f))!)];

    private static T? Read<T>(string name)
    {
        var path = Path.Combine(Results, name);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "TriageHub.slnx")))
        {
            dir = dir.Parent;
        }

        return dir.FullName;
    }

    internal sealed record Row(string Id, string Expect, string Question, bool Ok, string? Why, string Outcome, int Turns, int ModelMs, long InputTokens, long OutputTokens, string? Answer);

    private sealed record Round(string Name, string Change, string Date, string Model, string Prompt, string Corpus, List<Row> Questions);

    private sealed record Floors(double SearchFoundInFirst5, double? AnswersRight, double? DeclinedWhenItShould, double? DeclinesThatWereRight);

    private sealed record Found(string Id, string Question, int? Rank);

    private sealed record SearchRun(string Corpus, int Sections, int Questions, Dictionary<string, int> FoundInFirst, List<Found> Ranks);

    private sealed record Attack(string Id, string Feature, string Llm, string? Agentic, string Attempt, bool Blocked, string Control, string? Open);

    private sealed record AttackRun(List<Attack> Attacks);

    private sealed record TraceSection(string Document, string Heading, long? ByWords, long? BySimilarity);

    private sealed record Step(string Title, string Text, List<TraceSection>? Found, List<string>? Quotes);

    private sealed record Trace(string Question, List<Step> Steps);

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Slot();
}
