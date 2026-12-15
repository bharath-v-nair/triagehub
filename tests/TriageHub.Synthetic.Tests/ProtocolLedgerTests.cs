using TriageHub.Synthetic;

namespace TriageHub.Synthetic.Tests;

/// <summary>
/// The protocol assistant's ledger in simulated pilot B (ADR 0030, 0031) pins chapter 1's exact numbers for weeks 10-12:
/// questions 38, 52, 47; refusals 3, 4, 2; verified-quote rate 92, 94, 95 %. The rows are measured, not the plan read back.
/// </summary>
public class ProtocolLedgerTests
{
    private static readonly IReadOnlyList<ProtocolQuestionRow> Rows = ProtocolLedger.Rows(Outputs.DefaultSeed);

    [Fact]
    public void Weeks_10_to_12_match_chapter_1_exactly()
    {
        var weeks = ProtocolLedger.Weeks(Rows);

        Assert.Equal([10, 11, 12], weeks.Select(w => w.Week));
        Assert.Equal([38, 52, 47], weeks.Select(w => Rows.Count(r => PilotB.Week(r.AskedAt) == w.Week)));
        Assert.Equal([3, 4, 2], weeks.Select(w => Rows.Count(r => PilotB.Week(r.AskedAt) == w.Week && r.Outcome == "refused")));
        Assert.Equal([92, 94, 95], weeks.Select(w => (int)Math.Round(w.VerifiedQuoteRate)));
    }

    [Fact]
    public void The_ledger_is_the_same_for_the_same_seed_and_keeps_no_question_text()
    {
        static string Shape(IEnumerable<ProtocolQuestionRow> rows) =>
            string.Join("|", rows.Select(r => $"{r.AskedAt:O} {r.Outcome} {r.DurationMs} {r.Call?.InputTokens}"));
        Assert.Equal(Shape(Rows), Shape(ProtocolLedger.Rows(Outputs.DefaultSeed)));
        Assert.NotEqual(Shape(Rows), Shape(ProtocolLedger.Rows(Outputs.DefaultSeed + 1)));
        Assert.All(Rows.Where(r => r.QuestionHash is not null), r => Assert.Matches("^[0-9a-f]{64}$", r.QuestionHash!));
        Assert.All(Rows.Where(r => r.Outcome == "answered"), r => Assert.NotEmpty(r.Cited));
    }
}
