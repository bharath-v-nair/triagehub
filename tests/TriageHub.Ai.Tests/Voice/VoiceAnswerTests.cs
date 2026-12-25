using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Voice;

namespace TriageHub.Ai.Tests.Voice;

/// <summary>What the nurse gets when something fails: the rules read alone only where voice entry was seen to be on.</summary>
public sealed class VoiceAnswerTests
{
    private static readonly Func<Task<AiResult>> Fails = () => throw new InvalidOperationException("the call log cannot be written");

    private static Task<bool> SwitchFails() => throw new InvalidOperationException("the switch cannot be read");

    private static Func<Task<AiResult>> Gives(AiOutcome outcome) =>
        () => Task.FromResult(new AiResult(Guid.NewGuid(), AiFeatures.VoiceVitals, outcome, null, null, null));

    private static async Task<string> ReadAsync(Func<Task<bool>> isOn, Func<Task<AiResult>>? ask)
    {
        var reply = await VoiceEndpoints.AnswerAsync("pulse 61", isOn, ask, CancellationToken.None);
        return $"{reply.Outcome} {string.Join(' ', reply.Values.Select(v => $"{v.Sign}={v.Value}"))}".Trim();
    }

    [Fact]
    public async Task A_fault_while_voice_entry_is_off_gives_no_value() =>
        Assert.Equal("off", await ReadAsync(() => Task.FromResult(false), Fails));

    [Fact]
    public async Task A_switch_that_cannot_be_read_gives_no_value() =>
        Assert.Equal("unavailable", await ReadAsync(SwitchFails, Fails));

    [Fact]
    public async Task A_fault_while_it_is_on_leaves_the_reading_to_the_rules() =>
        Assert.Equal("read heartRate=61", await ReadAsync(() => Task.FromResult(true), Fails));

    [Theory] // the default: no second reader, so no missing one either
    [InlineData("pulse 61", "read")]
    [InlineData("pulse nearly 61", "nothing")]
    public async Task Without_the_model_reader_the_rules_answer_and_nothing_is_missing(string text, string expected)
    {
        var reply = await VoiceEndpoints.AnswerAsync(text, () => Task.FromResult(true), null, CancellationToken.None);

        Assert.Equal((expected, "rules", Guid.Empty), (reply.Outcome, reply.ReadBy, reply.CallId));
        Assert.Equal("off", (await VoiceEndpoints.AnswerAsync(text, () => Task.FromResult(false), null, CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(AiOutcome.OverBudget, "over_budget")]
    [InlineData(AiOutcome.Fallback, "unavailable")]
    public async Task Without_a_clear_value_the_reply_says_why_there_was_no_model(AiOutcome outcome, string expected)
    {
        var reply = await VoiceEndpoints.AnswerAsync("pulse nearly 61", () => Task.FromResult(true), Gives(outcome), CancellationToken.None);

        Assert.Equal((expected, "rules_fallback", 0), (reply.Outcome, reply.ReadBy, reply.Values.Count));
        Assert.Equal("not_sure", Assert.Single(reply.Refused).Problem);
    }
}
