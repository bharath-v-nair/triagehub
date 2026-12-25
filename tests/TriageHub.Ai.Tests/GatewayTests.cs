using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TriageHub.BuildingBlocks.Platform;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

public class GatewayTests
{
    private static readonly AiCaller Nurse = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    private const string Valid = """{"heartRate":{"value":112,"heard":"pulse one twelve"},"spo2":{"value":91,"heard":"sats 91"}}""";

    [Fact]
    public async Task A_valid_answer_comes_back_as_suggested_fields()
    {
        var model = new ScriptedChatClient(Valid);

        var result = await Gateway(model).SuggestAsync(Request("pulse one twelve, sats 91"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Suggested, result.Outcome);
        Assert.Equal(112, (int)result.Fields!["heartRate"]!["value"]!);
        Assert.Equal("v2", result.PromptVersion);
        Assert.Single(model.Calls);
    }

    [Fact]
    public async Task The_model_never_sees_planted_identifiers_and_the_answer_gets_them_back()
    {
        var model = new ScriptedChatClient("""{"heartRate":{"value":88,"heard":"[NAME_1] pulse 88"}}""");
        var request = Request("Lakshmi Plantedamma pulse 88, son on 9847012345, UHID TVM-ZZ-0099") with
        {
            Identifiers = new KnownIdentifiers(["Lakshmi Plantedamma"], [], ["TVM-ZZ-0099"]),
        };

        var result = await Gateway(model).SuggestAsync(request, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("Lakshmi", model.AllTextSent);
        Assert.DoesNotContain("9847012345", model.AllTextSent);
        Assert.DoesNotContain("TVM-ZZ-0099", model.AllTextSent);
        Assert.Equal("Lakshmi Plantedamma pulse 88", (string)result.Fields!["heartRate"]!["heard"]!);
    }

    [Fact]
    public async Task An_invalid_answer_gets_one_repair_try_that_can_succeed()
    {
        var model = new ScriptedChatClient("""{"heartRate":{"value":"fast","heard":"pulse fast"}}""", Valid);

        var result = await Gateway(model).SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Suggested, result.Outcome);
        Assert.Equal(2, model.Calls.Count);
        Assert.Contains("$.heartRate.value: Type", model.Calls[1].Last().Text);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"heartRate":{"value":90000,"heard":"pulse 90000"}}""")]
    [InlineData("""{"heartRate":{"value":112,"heard":"pulse 112"},"zone":"red"}""")]
    public async Task Invalid_twice_falls_back_to_enter_manually_and_never_keeps_part_of_it(string bad)
    {
        var model = new ScriptedChatClient(bad, bad, Valid);

        var result = await Gateway(model).SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.Null(result.Fields);
        Assert.Equal(AiResult.FallbackMessage, result.Message);
        Assert.Equal(2, model.Calls.Count);
    }

    [Fact]
    public async Task A_hallucinated_field_is_logged_without_its_name_or_content()
    {
        var logs = new ListLogger();
        var model = new ScriptedChatClient("""{"secretField":"Lakshmi Planted"}""", """{"secretField":"Lakshmi Planted"}""");

        await Gateway(model, logs).SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(2, logs.Lines.Count(l => l.Contains("1 unknown fields", StringComparison.Ordinal)));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("secretField", StringComparison.Ordinal) || l.Contains("Lakshmi", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_provider_error_falls_back_and_logs_only_the_error_type()
    {
        var logs = new ListLogger();
        var model = new ScriptedChatClient(new HttpRequestException("upstream said: Lakshmi Planted"));

        var result = await Gateway(model, logs).SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.Contains(logs.Lines, l => l.Contains("HttpRequestException", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, l => l.Contains("Lakshmi", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_model_configured_ai_is_off_and_nothing_is_sent()
    {
        var off = AiOptions.From(new ConfigurationBuilder().Build());
        var gateway = Gateway(ModelClients.Create(off, null, PromptCatalog.Embedded, TimeProvider.System), options: off);

        var result = await gateway.SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Off, result.Outcome);
        Assert.Equal(AiResult.OffMessage, result.Message);
    }

    [Fact]
    public async Task A_duplicate_key_is_an_invalid_answer_not_a_crash_and_its_name_is_not_logged()
    {
        var logs = new ListLogger();
        const string twice = """{"spo2":{"value":90,"heard":"sats 90"},"spo2":{"value":99,"heard":"sats 99"}}""";
        var model = new ScriptedChatClient(twice, twice);

        var result = await Gateway(model, logs).SuggestAsync(Request("sats 90 no 99"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.DoesNotContain(logs.Lines, l => l.Contains("spo2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_whole_number_written_with_a_decimal_point_is_still_an_integer()
    {
        var model = new ScriptedChatClient("""{"heartRate":{"value":112.0,"heard":"pulse 112"}}""");

        var result = await Gateway(model).SuggestAsync(Request("pulse 112"), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Suggested, result.Outcome);
        Assert.Single(model.Calls);
    }

    [Fact]
    public async Task Input_longer_than_the_cap_falls_back_without_calling_the_model()
    {
        var model = new ScriptedChatClient(Valid);

        var result = await Gateway(model).SuggestAsync(Request(new string('x', 4001)), TestContext.Current.CancellationToken);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task The_callers_cancellation_is_not_swallowed()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Gateway(new ScriptedChatClient(Valid)).SuggestAsync(Request("pulse 112"), cancel.Token));
    }

    [Fact]
    public async Task An_unknown_feature_is_a_programming_error()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Gateway(new ScriptedChatClient()).SuggestAsync(Request("x") with { Feature = "zone-picker" }, TestContext.Current.CancellationToken));
    }

    internal static readonly AiOptions Live = AiOptions.From(new ConfigurationBuilder().Build()) with { Mode = AiMode.Live };

    [Fact]
    public async Task A_photo_reaches_the_model_only_for_the_paper_photo_reader_and_only_when_photos_are_allowed()
    {
        byte[] jpeg = [0xFF, 0xD8, 1];
        var chat = new ScriptedChatClient("""{"ticked":[],"unsureBoxes":[],"unreadable":[]}""");
        var paper = new AiRequest(AiFeatures.PaperPhoto, "One form.", Nurse) { Photo = jpeg };
        Assert.Equal(AiOutcome.Off, (await Gateway(chat).SuggestAsync(paper, TestContext.Current.CancellationToken)).Outcome);
        Assert.Empty(chat.Calls);
        await Assert.ThrowsAsync<ArgumentException>(() => Gateway(chat).SuggestAsync(Request("pulse 112") with { Photo = jpeg }, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => Gateway(chat).SuggestAsync(paper with { Photo = null }, TestContext.Current.CancellationToken));
    }

    private static AiRequest Request(string input) => new(AiFeatures.VoiceVitals, input, Nurse);

    internal static AiGateway Gateway(
        Microsoft.Extensions.AI.IChatClient model, ILogger<AiGateway>? log = null, InMemoryControls? controls = null, AiOptions? options = null, TimeProvider? time = null,
        Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>? embedder = null)
    {
        controls ??= new InMemoryControls();
        return new(
            model, embedder ?? new TriageHub.Modules.Ai.Protocol.HashingEmbeddingGenerator(), PromptCatalog.Embedded, options ?? Live, controls, controls, new UuidV7Generator(TimeProvider.System), time ?? TimeProvider.System,
            log ?? NullLogger<AiGateway>.Instance);
    }
}

/// <summary>Keeps formatted log lines, to prove what is (not) logged.</summary>
internal sealed class ListLogger : ILogger<AiGateway>
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Lines)
        {
            Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception.Message));
        }
    }
}
