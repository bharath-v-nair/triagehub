using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Polly.CircuitBreaker;
using TriageHub.Modules.Ai.Contracts;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>Timeouts, retries that honour Retry-After, the circuit breaker and cancellation, around a scripted model.</summary>
public class ResilienceTests
{
    private const string Valid = """{"heartRate":{"value":112,"heard":"pulse one twelve"}}""";

    private static readonly AiResilience Fast = new()
    {
        AttemptTimeout = TimeSpan.FromMilliseconds(200),
        TotalTimeout = TimeSpan.FromSeconds(5),
        MaxRetries = 2,
        BaseDelay = TimeSpan.FromMilliseconds(1),
        RetryAfterCap = TimeSpan.FromSeconds(2),
        BreakerMinimumCalls = 4,
        BreakDuration = TimeSpan.FromSeconds(30),
    };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ResilientChatClient Resilient(IChatClient model, AiResilience? settings = null) => new(model, settings ?? Fast, TimeProvider.System);

    private static Task<ChatResponse> AskAsync(IChatClient client, CancellationToken? cancel = null) =>
        client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], null, cancel ?? Cancel);

    [Fact]
    public async Task A_rate_limit_with_a_short_retry_after_is_retried()
    {
        var model = new ScriptedChatClient(Status(429, retryAfter: "0"), Status(503), Valid);

        var response = await AskAsync(Resilient(model));

        Assert.Equal(Valid, response.Text);
        Assert.Equal(3, model.Calls.Count);
    }

    [Fact]
    public async Task A_retry_after_longer_than_the_cap_is_not_waited_for()
    {
        var model = new ScriptedChatClient(Status(429, retryAfter: "60"), Valid);

        await Assert.ThrowsAsync<ClientResultException>(() => AskAsync(Resilient(model)));

        Assert.Single(model.Calls);
    }

    [Fact]
    public async Task Failing_photos_do_not_stop_the_other_features()
    {
        var model = new ScriptedChatClient(Status(503), Status(503), Status(503), Status(503), Valid);
        var client = Resilient(model, Fast with { MaxRetries = 0 });
        var photo = new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 0xFF, 0xD8 }, "image/jpeg")]);
        for (var i = 0; i < 4; i++)
        {
            await Assert.ThrowsAsync<ClientResultException>(() => client.GetResponseAsync([photo], null, Cancel));
        }

        await Assert.ThrowsAsync<BrokenCircuitException>(() => client.GetResponseAsync([photo], null, Cancel));
        Assert.Equal(Valid, (await AskAsync(client)).Text);
    }

    [Fact]
    public async Task A_client_error_is_not_retried()
    {
        var model = new ScriptedChatClient(Status(400), Valid);

        await Assert.ThrowsAsync<ClientResultException>(() => AskAsync(Resilient(model)));

        Assert.Single(model.Calls);
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("soon", -1)]
    public void Retry_after_is_read_as_seconds_and_garbage_is_ignored(string header, int seconds)
    {
        var error = ProviderError.Classify(Status(429, retryAfter: header));

        Assert.True(error.Transient);
        Assert.Equal(seconds < 0 ? null : TimeSpan.FromSeconds(seconds), error.RetryAfter);
    }

    [Fact]
    public void Retry_after_as_an_http_date_is_read_as_the_wait_until_then()
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(30).ToString("R");

        var wait = ProviderError.Classify(Status(503, retryAfter: at)).RetryAfter!.Value;

        Assert.InRange(wait.TotalSeconds, 25, 31);
    }

    [Fact]
    public async Task A_slow_attempt_is_cut_and_retried_and_a_model_that_is_always_slow_falls_back()
    {
        var slow = new SlowChatClient(TimeSpan.FromSeconds(10));

        var result = await GatewayTests.Gateway(Resilient(slow)).SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, "pulse 112", Nurse), Cancel);

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.Equal(1 + Fast.MaxRetries, slow.Calls);
    }

    [Fact]
    public async Task The_callers_cancellation_stops_at_once_without_retries()
    {
        var slow = new SlowChatClient(TimeSpan.FromSeconds(10));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

        var asking = AskAsync(Resilient(slow, Fast with { AttemptTimeout = TimeSpan.FromSeconds(5) }), cancel.Token);
        // Cancelled once the call runs: on a busy machine a fixed wait can end before the first call starts.
        await slow.Started;
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);

        Assert.Equal(1, slow.Calls);
    }

    [Fact]
    public async Task After_repeated_failures_the_breaker_opens_and_calls_fail_fast_without_reaching_the_model()
    {
        var model = new ScriptedChatClient([.. Enumerable.Range(0, 12).Select(_ => (object)Status(503))]);
        var client = Resilient(model, Fast with { MaxRetries = 0 });

        for (var i = 0; i < Fast.BreakerMinimumCalls; i++)
        {
            await Assert.ThrowsAsync<ClientResultException>(() => AskAsync(client));
        }

        await Assert.ThrowsAsync<BrokenCircuitException>(() => AskAsync(client));
        Assert.Equal(Fast.BreakerMinimumCalls, model.Calls.Count);
    }

    [Fact]
    public async Task An_open_breaker_ends_as_the_gateways_fallback()
    {
        var model = new ScriptedChatClient([.. Enumerable.Range(0, 12).Select(_ => (object)Status(500))]);
        var gateway = GatewayTests.Gateway(Resilient(model, Fast with { MaxRetries = 0 }));

        AiResult result = null!;
        for (var i = 0; i < Fast.BreakerMinimumCalls + 1; i++)
        {
            result = await gateway.SuggestAsync(new AiRequest(AiFeatures.VoiceVitals, "pulse 112", Nurse), Cancel);
        }

        Assert.Equal(AiOutcome.Fallback, result.Outcome);
        Assert.Equal(AiResult.FallbackMessage, result.Message);
    }

    [Fact]
    public async Task Provider_errors_lose_their_text_but_keep_status_and_retry_after()
    {
        var model = new ScriptedChatClient(new ClientResultException("echo: Ravi Planted pulse 88", new FakeResponse(429, "0")), Valid);
        var scrubbed = new ProviderErrorScrubber(model);

        var error = await Assert.ThrowsAsync<ProviderFailure>(() => AskAsync(new ProviderErrorScrubber(new ScriptedChatClient(new ClientResultException("echo: Ravi Planted", new FakeResponse(503, "2"))))));
        Assert.DoesNotContain("Ravi", error.Message);
        Assert.Equal(503, error.Status);
        Assert.Equal(TimeSpan.FromSeconds(2), error.RetryAfter);

        Assert.Equal(Valid, (await AskAsync(Resilient(scrubbed))).Text);
        Assert.Equal(2, model.Calls.Count);
    }

    [Fact]
    public void The_http_clients_own_timeout_counts_as_transient()
    {
        Assert.True(ProviderError.Classify(new TaskCanceledException("timed out", new TimeoutException())).Transient);
        Assert.False(ProviderError.Classify(new OperationCanceledException()).Transient);
    }

    private static readonly AiCaller Nurse = new(Guid.CreateVersion7(), Guid.CreateVersion7());

    private static ClientResultException Status(int status, string? retryAfter = null) =>
        new($"HTTP {status}", new FakeResponse(status, retryAfter));

    /// <summary>A model that never answers in time; counts how often it was asked.</summary>
    private sealed class SlowChatClient(TimeSpan delay) : IChatClient
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public int Calls => _calls;

        public Task Started => _started.Task;

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            _started.TrySetResult();
            await Task.Delay(delay, cancellationToken);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, Valid));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>The provider's HTTP response, as the OpenAI client exposes it on a failed call.</summary>
    private sealed class FakeResponse(int status, string? retryAfter) : PipelineResponse
    {
        public override int Status => status;

        public override string ReasonPhrase => "";

        public override Stream? ContentStream { get; set; }

        public override BinaryData Content => BinaryData.Empty;

        protected override PipelineResponseHeaders HeadersCore => new FakeHeaders(retryAfter);

        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => BinaryData.Empty;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(BinaryData.Empty);

        public override void Dispose()
        {
        }
    }

    private sealed class FakeHeaders(string? retryAfter) : PipelineResponseHeaders
    {
        private IEnumerable<KeyValuePair<string, string>> All =>
            retryAfter is null ? [] : [KeyValuePair.Create("Retry-After", retryAfter)];

        public override bool TryGetValue(string name, out string? value)
        {
            value = string.Equals(name, "Retry-After", StringComparison.OrdinalIgnoreCase) ? retryAfter : null;
            return value is not null;
        }

        public override bool TryGetValues(string name, out IEnumerable<string>? values)
        {
            var found = TryGetValue(name, out var value);
            values = found ? [value!] : null;
            return found;
        }

        public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() => All.GetEnumerator();
    }
}
