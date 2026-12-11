using Microsoft.Extensions.Time.Testing;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>Feature switch, token budget and the call log, through the gateway.</summary>
public class ControlsTests
{
    private const string Valid = """{"heartRate":{"value":112,"heard":"pulse 112"}}""";
    private static readonly Guid Site = Guid.CreateVersion7();

    [Fact]
    public async Task A_feature_switched_off_at_the_site_answers_off_and_calls_no_model()
    {
        var controls = new InMemoryControls();
        controls.Off.Add((Site, AiFeatures.VoiceVitals));
        var model = new ScriptedChatClient(Valid);

        var result = await GatewayTests.Gateway(model, controls: controls).SuggestAsync(Request(Nurse()), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Off, result.Outcome);
        Assert.Equal(AiResult.OffMessage, result.Message);
        Assert.Empty(model.Calls);
        Assert.Equal(AiOutcome.Off, Assert.Single(controls.Calls).Outcome);
    }

    [Fact]
    public async Task Switching_back_on_works_on_the_next_call()
    {
        var controls = new InMemoryControls();
        controls.Off.Add((Site, AiFeatures.VoiceVitals));
        var gateway = GatewayTests.Gateway(new ScriptedChatClient(Valid), controls: controls);
        var nurse = Nurse();

        Assert.Equal(AiOutcome.Off, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);
        controls.Off.Clear();
        Assert.Equal(AiOutcome.Suggested, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task A_person_over_the_daily_budget_gets_over_budget_and_others_still_get_help()
    {
        var controls = new InMemoryControls();
        var options = GatewayTests.Live with { UserTokensPerDay = 200 };
        var (nurse, other) = (Nurse(), Nurse());
        var gateway = GatewayTests.Gateway(new ScriptedChatClient(Valid, Valid, Valid), controls: controls, options: options);

        Assert.Equal(AiOutcome.Suggested, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(AiOutcome.Suggested, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);
        var third = await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.OverBudget, third.Outcome);
        Assert.Equal(AiResult.OverBudgetMessage, third.Message);
        Assert.Equal(AiOutcome.Suggested, (await gateway.SuggestAsync(Request(other), TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task The_feature_budget_counts_everyone_at_the_site()
    {
        var controls = new InMemoryControls();
        var gateway = GatewayTests.Gateway(new ScriptedChatClient(Valid, Valid), controls: controls, options: GatewayTests.Live with { FeatureTokensPerDay = 120 });

        await gateway.SuggestAsync(Request(Nurse()), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.OverBudget, (await gateway.SuggestAsync(Request(Nurse()), TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task The_budget_resets_at_midnight_ist_not_utc()
    {
        var controls = new InMemoryControls();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 18, 25, 0, TimeSpan.Zero)); // 23:55 IST
        var gateway = GatewayTests.Gateway(new ScriptedChatClient(Valid, Valid, Valid), controls: controls, options: GatewayTests.Live with { UserTokensPerDay = 100 }, time: time);
        var nurse = Nurse();

        await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken);
        Assert.Equal(AiOutcome.OverBudget, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);

        time.Advance(TimeSpan.FromMinutes(10)); // 00:05 IST, still 12 Dec in UTC
        Assert.Equal(AiOutcome.Suggested, (await gateway.SuggestAsync(Request(nurse), TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task Every_call_is_logged_with_tokens_and_an_estimated_cost_but_no_content()
    {
        var controls = new InMemoryControls();

        var result = await GatewayTests.Gateway(new ScriptedChatClient(Valid), controls: controls).SuggestAsync(Request(Nurse()), TestContext.Current.CancellationToken);

        var call = Assert.Single(controls.Calls);
        Assert.Equal(result.CallId, call.CallId);
        Assert.Equal((100L, 20L, 1), (call.InputTokens, call.OutputTokens, call.Attempts));
        Assert.Equal(0.00008m, call.EstimatedCostUsd); // 100 × 0.30 + 20 × 2.50 per million
        Assert.Equal("v1", call.PromptVersion);
        Assert.Equal(AiOptions.DefaultModel, call.Model);
    }

    private static AiCaller Nurse() => new(Guid.CreateVersion7(), Site);

    private static AiRequest Request(AiCaller caller) => new(AiFeatures.VoiceVitals, "pulse 112", caller);
}
