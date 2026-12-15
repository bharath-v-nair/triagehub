using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TriageHub.Synthetic;

/// <summary>How one week of "Ask the protocol" went at S01: counts by outcome (ADR 0031). Simulated.</summary>
/// <param name="ModelAnswers">Questions the model answered with citations: verified (first try or after one repair) plus no verified answer.</param>
public sealed record ProtocolWeek(
    int Week, int Questions, int Refusals, int GuardRefusals, int ModelRefusals, int Verified, int Repaired, int NoVerifiedAnswer,
    int CacheHits, int NotFound, int Unavailable, long InputTokens, long OutputTokens, decimal CostUsd)
{
    public int ModelAnswers => Verified + NoVerifiedAnswer;

    /// <summary>Answers shown with every quote verified, out of the answers the model gave with citations.</summary>
    public double VerifiedQuoteRate => ModelAnswers == 0 ? 0 : Math.Round(100.0 * Verified / ModelAnswers, 1);
}

/// <summary>One row of <c>ai.protocol_question</c> and, when the model was called, its <c>ai.call</c> row.</summary>
public sealed record ProtocolQuestionRow(
    Guid Id, Guid StaffId, DateTimeOffset AskedAt, string Outcome, string? Refusal, bool CacheHit, string? PromptVersion, string[] Retrieved,
    string[] Cited, string? QuestionHash, int DurationMs, ProtocolCallRow? Call);

public sealed record ProtocolCallRow(Guid Id, string Outcome, int Attempts, long InputTokens, long OutputTokens, decimal CostUsd, int DurationMs, string[] Fields);

/// <summary>
/// The AI0 ledger rows of the protocol assistant in simulated pilot B, weeks 10-12 (Mon 5 - Fri 23 Oct 2026, ADR 0030 and
/// 0031): the exact counts of chapter 1 (questions 38, 52, 47; refusals 3, 4, 2; verified-quote rate 92, 94, 95 %), and
/// the times, tokens, durations and costs drawn from labelled ranges. The questions are the eval set's (identifier-free),
/// so their hashes and the chunks they cite are real; the top questions recur, which is what fills the answer cache.
/// </summary>
public static class ProtocolLedger
{
    public const string Model = "gemini-3.6-flash";
    public const string PromptVersion = "v1";
    public const string CorpusVersion = "2026-10-05.1";
    public const string Feature = "protocol-assistant";

    // Gemini Flash list price per million tokens (AiOptions defaults): input 0.30 USD, output 2.50 USD.
    private const decimal InputUsdPerMillion = 0.30m;
    private const decimal OutputUsdPerMillion = 2.50m;

    /// <summary>The weekly plan: (guard refusals, model refusals, verified first try, verified after repair, no verified answer, cache hits, not found, unavailable).</summary>
    public static readonly IReadOnlyDictionary<int, (int Guard, int ModelRefused, int First, int Repaired, int NoVerified, int Cache, int NotFound, int Unavailable)> Plan =
        new Dictionary<int, (int, int, int, int, int, int, int, int)>
        {
            [10] = (2, 1, 20, 3, 2, 7, 2, 1),
            [11] = (3, 1, 29, 3, 2, 11, 2, 1),
            [12] = (2, 0, 18, 1, 1, 22, 2, 1),
        };

    /// <summary>The questions nurses asked most, with the chunk the answer cites. Weight: how often it is asked.</summary>
    private static readonly (string Question, string Cited, double Weight)[] Topics =
    [
        ("How often do I re-triage a Yellow patient?", "sop01:intervals-by-zone", 9),
        ("What do I do when the network is down?", "sop02:network-down-wi-fi-drop", 7),
        ("Can a nurse lower a Red zone?", "sop05:red-is-locked-for-nurses", 6),
        ("What SpO2 makes a patient Red?", "go998:2-triage-format-reproduced-in-original/red/a-physiological", 5),
        ("What reason do I give for lowering a zone?", "sop05:lowering-a-zone", 5),
        ("How do I register an unknown patient?", "sop03:unknown-patient", 4),
        ("What happens to triages saved offline?", "guide:offline", 4),
        ("How long can a patient stay in the ED?", "sop04:the-24-hour-limit", 3),
        ("What does the violet triage overdue label mean?", "guide:the-board", 3),
        ("When do I mark left without being seen?", "sop04:left-without-being-seen", 3),
        ("How do I enter a paper form after an outage?", "sop02:after-the-outage-entering-paper-forms", 3),
        ("Which cases are medico-legal?", "sop03:medico-legal-case-mlc", 2),
        ("What do I do with a sync conflict?", "sop02:sync-conflict", 2),
        ("What does a re-triage include?", "sop01:what-a-re-triage-includes", 2),
        ("Who re-triages the patients in each area?", "sop01:who-does-it", 2),
        ("What is the Yellow heart rate range?", "go998:2-triage-format-reproduced-in-original/yellow/a-physiological", 2),
        ("When is handover at the triage desk?", "sop04:handover-at-the-triage-desk", 1),
        ("How is a brought dead patient recorded?", "sop03:brought-dead", 1),
        ("What do I do with a duplicate registration?", "sop03:duplicates", 1),
        ("What does a range warning mean?", "sop05:range-warnings", 1),
    ];

    private static readonly string[] NotFoundQuestions =
    [
        "Where is the oxygen cylinder store key kept?",
        "What is the canteen timing for night staff?",
        "How do I book the CT scanner?",
    ];

    private static readonly string[] OtherChunks =
    [
        "sop01:purpose", "sop02:principle", "sop05:the-suggested-zone", "sop05:raising-a-zone", "guide:triaging-a-patient",
        "guide:late-entries", "go998:4-verbatim-operational-instructions:1", "go998:1-full-order-text-page-by-page/pdf-page-2:1",
        "sop04:shifts", "sop03:when-the-name-becomes-known", "go998:2-triage-format-reproduced-in-original/green/a-physiological",
    ];

    public static IReadOnlyList<ProtocolQuestionRow> Rows(ulong seed)
    {
        var rows = new List<ProtocolQuestionRow>();
        var answered = new HashSet<string>(StringComparer.Ordinal);
        var n = 0;
        foreach (var (week, plan) in Plan.OrderBy(p => p.Key))
        {
            var rng = Rng.For(seed, $"protocol-week-{week}");
            var kinds = new List<string>();
            kinds.AddRange(Enumerable.Repeat("guard", plan.Guard));
            kinds.AddRange(Enumerable.Repeat("model_refused", plan.ModelRefused));
            kinds.AddRange(Enumerable.Repeat("first", plan.First));
            kinds.AddRange(Enumerable.Repeat("repaired", plan.Repaired));
            kinds.AddRange(Enumerable.Repeat("no_verified", plan.NoVerified));
            kinds.AddRange(Enumerable.Repeat("cache", plan.Cache));
            kinds.AddRange(Enumerable.Repeat("not_found", plan.NotFound));
            kinds.AddRange(Enumerable.Repeat("unavailable", plan.Unavailable));
            var times = kinds.Select(_ => AskedAt(rng, week)).Order().ToList();

            // Cache hits can only follow an answer, so they take the latest times of the week and the topics already answered.
            var order = Shuffle(rng, kinds.Where(k => k != "cache").ToList());
            order.AddRange(kinds.Where(k => k == "cache"));
            for (var i = 0; i < order.Count; i++)
            {
                rows.Add(Row(rng, ++n, order[i], times[i], answered));
            }
        }

        return rows;
    }

    public static IReadOnlyList<ProtocolWeek> Weeks(IReadOnlyList<ProtocolQuestionRow> rows) =>
    [
        .. rows.GroupBy(r => PilotB.Week(r.AskedAt)).OrderBy(g => g.Key).Select(g => new ProtocolWeek(
            g.Key,
            g.Count(),
            g.Count(r => r.Outcome == "refused"),
            g.Count(r => r.Outcome == "refused" && r.Call is null),
            g.Count(r => r.Outcome == "refused" && r.Call is not null),
            g.Count(r => r.Outcome == "answered" && !r.CacheHit),
            g.Count(r => r.Outcome == "answered" && r.Call?.Attempts == 2),
            g.Count(r => r.Outcome == "no_verified_answer"),
            g.Count(r => r.CacheHit),
            g.Count(r => r.Outcome == "not_found"),
            g.Count(r => r.Outcome == "unavailable"),
            g.Sum(r => r.Call?.InputTokens ?? 0),
            g.Sum(r => r.Call?.OutputTokens ?? 0),
            g.Sum(r => r.Call?.CostUsd ?? 0))),
    ];

    /// <summary>Idempotent inserts, run as <c>triagehub_system</c> (system scope) like the rest of pilot B.</summary>
    public static string Sql(IReadOnlyList<ProtocolQuestionRow> rows)
    {
        var site = Ids.Site(PilotB.Site);
        var sql = new StringBuilder("begin;\nselect set_config('app.scope', 'system', true);\n");
        foreach (var r in rows)
        {
            if (r.Call is { } c)
            {
                sql.Append(CultureInfo.InvariantCulture, $"""
                    insert into ai.call (id, site_id, staff_id, feature, prompt_version, model, outcome, attempts, input_tokens, output_tokens, estimated_cost_usd, started_at, fields, duration_ms)
                    values ('{c.Id}', '{site}', '{r.StaffId}', '{Feature}', '{PromptVersion}', '{Model}', '{c.Outcome}', {c.Attempts}, {c.InputTokens}, {c.OutputTokens}, {c.CostUsd}, '{r.AskedAt.AddMilliseconds(120):O}', {Array(c.Fields)}, {c.DurationMs})
                    on conflict do nothing;

                    """);
            }

            sql.Append(CultureInfo.InvariantCulture, $"""
                insert into ai.protocol_question (id, site_id, staff_id, asked_at, outcome, refusal, cache_hit, corpus_version, prompt_version, call_id, retrieved, cited, question_hash, duration_ms)
                values ('{r.Id}', '{site}', '{r.StaffId}', '{r.AskedAt:O}', '{r.Outcome}', {Text(r.Refusal)}, {(r.CacheHit ? "true" : "false")}, '{CorpusVersion}', {Text(r.PromptVersion)}, {Text(r.Call?.Id.ToString())}, {Array(r.Retrieved)}, {Array(r.Cited)}, {Text(r.QuestionHash)}, {r.DurationMs})
                on conflict do nothing;

                """);
        }

        return sql.Append("commit;\n").ToString();
    }

    /// <summary>SHA-256 of the normalised question, as the server keeps it (lower case, single spaces, no closing punctuation).</summary>
    public static string Hash(string question)
    {
        var normalised = string.Join(' ', question.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('?', '.', '!', ' ');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalised)));
    }

    private static ProtocolQuestionRow Row(Rng rng, int n, string kind, DateTimeOffset at, HashSet<string> answered)
    {
        var id = Guid.Parse($"01930000-0010-7000-8000-{n:000000000000}");
        var callId = Guid.Parse($"01930000-0011-7000-8000-{n:000000000000}");
        var staff = PilotB.Nurse(rng.Between(1, PilotB.Nurses));
        if (kind == "guard")
        {
            // Refused before retrieval: no hash, no prompt, no call. Mostly dose questions, sometimes one patient's zone.
            return new(id, staff, at, "refused", rng.Chance(0.7) ? "treatment" : "patient_zone", false, null, [], [], null, rng.Between(4, 18), null);
        }

        if (kind == "cache")
        {
            var topic = Topic(rng, t => answered.Contains(t.Question));
            return new(id, staff, at, "answered", null, true, PromptVersion, [], [topic.Cited], Hash(topic.Question), rng.Between(18, 60), null);
        }

        if (kind == "not_found")
        {
            var question = rng.Pick(NotFoundQuestions);
            var call = Call(rng, callId, "suggested", 1);
            return new(id, staff, at, "not_found", null, false, PromptVersion, Retrieved(rng, rng.Pick(OtherChunks)), [], Hash(question), call.DurationMs + rng.Between(90, 220), call);
        }

        var chosen = kind == "model_refused"
            ? (Question: "Is chest pain with sweating a heart attack?", Cited: "go998:2-triage-format-reproduced-in-original/red/b-medical-fast-track", Weight: 1.0)
            : Topic(rng, _ => true);
        var retrieved = Retrieved(rng, chosen.Cited);
        var hash = Hash(chosen.Question);
        switch (kind)
        {
            case "model_refused":
                {
                    var call = Call(rng, callId, "suggested", 1);
                    return new(id, staff, at, "refused", "treatment", false, PromptVersion, retrieved, [], hash, call.DurationMs + rng.Between(90, 220), call);
                }

            case "unavailable":
                {
                    // Rate-limited (429) through the retries, then the breaker opened: the total timeout, no tokens counted.
                    var call = new ProtocolCallRow(callId, "fallback", 1, 0, 0, 0m, rng.Between(7_800, 10_000), []);
                    return new(id, staff, at, "unavailable", null, false, PromptVersion, retrieved, [], hash, call.DurationMs + rng.Between(90, 220), call);
                }

            case "no_verified":
                {
                    var call = Call(rng, callId, "fallback", 2);
                    return new(id, staff, at, "no_verified_answer", null, false, PromptVersion, retrieved, [], hash, call.DurationMs + rng.Between(90, 220), call);
                }

            default:
                {
                    answered.Add(chosen.Question);
                    var call = Call(rng, callId, "suggested", kind == "repaired" ? 2 : 1);
                    return new(id, staff, at, "answered", null, false, PromptVersion, retrieved, [chosen.Cited], hash, call.DurationMs + rng.Between(90, 220), call);
                }
        }
    }

    private static (string Question, string Cited, double Weight) Topic(Rng rng, Func<(string Question, string Cited, double Weight), bool> allowed)
    {
        var pool = Topics.Where(allowed).ToList();
        if (pool.Count == 0)
        {
            pool = [.. Topics];
        }

        var total = pool.Sum(t => t.Weight);
        var x = rng.NextDouble() * total;
        foreach (var t in pool)
        {
            x -= t.Weight;
            if (x <= 0)
            {
                return t;
            }
        }

        return pool[^1];
    }

    /// <summary>Tokens: system prompt (~700) + question + five chunks (~1,300); a repair resends it all with the problems.</summary>
    private static ProtocolCallRow Call(Rng rng, Guid id, string outcome, int attempts)
    {
        var input = (long)Math.Round(rng.LogNormal(2_050, 0.12));
        var output = (long)Math.Round(rng.LogNormal(125, 0.25));
        var duration = (int)Math.Round(rng.LogNormal(1_850, 0.3));
        if (attempts == 2)
        {
            input = input * 2 + output + rng.Between(40, 90);
            output += (long)Math.Round(rng.LogNormal(120, 0.25));
            duration += (int)Math.Round(rng.LogNormal(1_900, 0.3));
        }

        var cost = Math.Round((input * InputUsdPerMillion + output * OutputUsdPerMillion) / 1_000_000m, 6);
        return new(id, outcome, attempts, input, output, cost, duration, outcome == "suggested" ? ["kind", "answer", "citations"] : []);
    }

    private static string[] Retrieved(Rng rng, string first)
    {
        var rest = Shuffle(rng, OtherChunks.Where(c => c != first).ToList()).Take(4);
        return [first, .. rest];
    }

    /// <summary>A weekday of the week (Mon-Fri), mostly in the day and evening shifts, IST.</summary>
    private static DateTimeOffset AskedAt(Rng rng, int week)
    {
        var day = PilotB.Start.AddDays((week - 1) * 7 + rng.Between(0, 4));
        var hour = rng.Weighted([("8", 3), ("10", 4), ("12", 3), ("14", 3), ("16", 4), ("18", 3), ("21", 1), ("2", 0.5)]);
        var at = day.ToDateTime(new TimeOnly(int.Parse(hour, CultureInfo.InvariantCulture), 0)).AddMinutes(rng.Between(0, 119)).AddSeconds(rng.Between(0, 59));
        return new DateTimeOffset(at, Generator.Ist);
    }

    private static List<T> Shuffle<T>(Rng rng, List<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = rng.Between(0, i);
            (items[i], items[j]) = (items[j], items[i]);
        }

        return items;
    }

    private static string Text(string? value) => value is null ? "null" : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string Array(string[] values) => $"array[{string.Join(", ", values.Select(v => Text(v)))}]::text[]";
}
