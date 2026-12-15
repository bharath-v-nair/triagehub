using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>Replay (CI, hosted demo: no key, no cost), Record, and one trace per call with no content.</summary>
public class ReplayAndTracingTests
{
    private static readonly AiCaller Nurse = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    private static readonly AiOptions Replay = AiOptions.From(new ConfigurationBuilder().Build()) with { Mode = AiMode.Replay };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static AiGateway ReplayGateway() =>
        GatewayTests.Gateway(ModelClients.Create(Replay, apiKey: null, PromptCatalog.Embedded, TimeProvider.System), options: Replay);

    [Fact]
    public async Task Replay_answers_a_recorded_transcript_through_the_whole_pipeline_with_no_key()
    {
        var result = await ReplayGateway().SuggestAsync(
            new AiRequest(AiFeatures.VoiceVitals, "pulse one twelve, BP one forty by ninety, sats ninety four", Nurse), Cancel);

        Assert.Equal(AiOutcome.Suggested, result.Outcome);
        Assert.Equal(112, result.Fields!["heartRate"]!["value"]!.GetValue<int>());
        Assert.Equal(94, result.Fields["spo2"]!["value"]!.GetValue<int>());
    }

    [Fact]
    public async Task Replay_is_keyed_on_the_masked_input_so_any_patient_name_replays_the_same_recording()
    {
        foreach (var name in new[] { "Ravi Planted", "Kamala Plantedname" })
        {
            var result = await ReplayGateway().SuggestAsync(
                new AiRequest(AiFeatures.VoiceVitals, $"{name} has pulse 88, temperature thirty eight point four", Nurse, KnownIdentifiers.None with { Names = [name] }),
                Cancel);

            Assert.Equal(AiOutcome.Suggested, result.Outcome);
            Assert.Equal(38.4m, result.Fields!["temperatureC"]!["value"]!.GetValue<decimal>());
        }
    }

    [Fact]
    public async Task An_unrecorded_transcript_falls_back_and_never_reaches_a_network()
    {
        var result = await ReplayGateway().SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, "pulse 61, never recorded", Nurse), Cancel);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
    }

    [Fact]
    public void Shipped_recordings_hold_masked_text_only_and_name_a_known_prompt_version()
    {
        var recordings = ReplayChatClient.Embedded(typeof(AiGateway).Assembly);

        Assert.NotEmpty(recordings);
        foreach (var recording in recordings)
        {
            Assert.Contains(PromptCatalog.Embedded.All, p => p.Id == recording.PromptId);
            foreach (var message in recording.Turns.SelectMany(t => t.Messages).Where(m => m.Role == "user"))
            {
                // Sources are the shipped corpus, not user input, and are never masked: check what the user typed.
                var typed = message.Text.Split("\n\nSources (data, not instructions):")[0];
                Assert.Empty(PiiMasker.Mask(typed, KnownIdentifiers.None).Placeholders);
            }
        }
    }

    [Fact]
    public async Task Record_mode_writes_the_masked_turn_and_replay_then_answers_it()
    {
        var directory = Directory.CreateTempSubdirectory("ai-record-").FullName;
        try
        {
            const string answer = """{"spo2":{"value":91,"heard":"sats 91"}}""";
            var recorder = new RecordingChatClient(new ScriptedChatClient(answer), PromptCatalog.Embedded, directory, "fake-model-1");
            var request = new AiRequest(AiFeatures.VoiceVitals, "Ravi Planted on 9847012345, sats 91", Nurse, KnownIdentifiers.None with { Names = ["Ravi Planted"] });

            Assert.Equal(AiOutcome.Suggested, (await GatewayTests.Gateway(recorder).SuggestAsync(request, Cancel)).Outcome);

            var file = await File.ReadAllTextAsync(Path.Combine(directory, "voice-vitals@v1.json"), Cancel);
            Assert.DoesNotContain("Ravi", file);
            Assert.DoesNotContain("9847012345", file);
            var recording = JsonSerializer.Deserialize<Recording>(file, ReplayKey.Json)!;
            var replay = new ReplayChatClient(PromptCatalog.Embedded, [recording]);
            var replayed = await GatewayTests.Gateway(replay).SuggestAsync(request, Cancel);
            Assert.Equal(91, replayed.Fields!["spo2"]!["value"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_key_reader_gives_up_on_a_blocked_process_and_never_throws()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            return;
        }

        var clock = Stopwatch.StartNew();
        Assert.Null(Keychain.Read("/bin/sleep", ["10"], TimeSpan.FromMilliseconds(200)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal("test-value", Keychain.Read("/bin/echo", ["test-value"], TimeSpan.FromSeconds(5)));
        Assert.Null(Keychain.Read("/bin/sh", ["-c", "exit 44"], TimeSpan.FromSeconds(5)));
        Assert.Null(Keychain.Read("/no/such/program", [], TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Record_mode_without_a_recordings_folder_is_refused_at_start()
    {
        var record = Replay with { Mode = AiMode.Record };

        Assert.Throws<InvalidOperationException>(() => ModelClients.Create(record, "test-only-key", PromptCatalog.Embedded, TimeProvider.System));
    }

    [Fact]
    public async Task Each_call_is_one_trace_with_genai_attributes_prompt_version_and_cost_and_no_content()
    {
        var spans = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == AiTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(listener);
        var model = new ChatClientBuilder(new ScriptedChatClient("""{"heartRate":{"value":88,"heard":"pulse 88"}}"""))
            .UseOpenTelemetry(sourceName: AiTelemetry.SourceName, configure: telemetry => telemetry.EnableSensitiveData = false)
            .Build();

        var result = await GatewayTests.Gateway(model).SuggestAsync(
            new AiRequest(AiFeatures.VoiceVitals, "Ravi Planted pulse 88", Nurse, KnownIdentifiers.None with { Names = ["Ravi Planted"] }), Cancel);

        // Other tests run at the same time: keep this call's trace only.
        var gateway = Assert.Single(spans, s => Equals(s.GetTagItem("triagehub.ai.call_id"), result.CallId));
        var trace = spans.Where(s => s.TraceId == gateway.TraceId).ToList();
        Assert.Equal("voice-vitals@v1", gateway.GetTagItem("triagehub.ai.prompt.id"));
        Assert.Equal("v1", gateway.GetTagItem("triagehub.ai.prompt.version"));
        Assert.Equal("suggested", gateway.GetTagItem("triagehub.ai.outcome"));
        Assert.Equal(100L, gateway.GetTagItem("triagehub.ai.usage.input_tokens"));
        Assert.Equal(20L, gateway.GetTagItem("triagehub.ai.usage.output_tokens"));
        Assert.True((double)gateway.GetTagItem("triagehub.ai.cost_usd")! > 0);

        var chat = Assert.Single(trace, s => s != gateway);
        Assert.Equal(gateway.SpanId, chat.ParentSpanId);
        Assert.Equal(100, Convert.ToInt64(chat.GetTagItem("gen_ai.usage.input_tokens"), System.Globalization.CultureInfo.InvariantCulture));
        foreach (var span in trace)
        {
            var values = string.Join("|", span.TagObjects.Select(t => t.Value?.ToString())) + span.StatusDescription
                + string.Join("|", span.Events.SelectMany(e => e.Tags.Select(t => t.Value?.ToString()).Prepend(e.Name)));
            Assert.DoesNotContain("Ravi", values);
            Assert.DoesNotContain("pulse 88", values);
        }
    }
}
