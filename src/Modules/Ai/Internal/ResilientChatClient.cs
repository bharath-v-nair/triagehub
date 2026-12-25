using System.ClientModel;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>
/// Timeouts, retries and a circuit breaker around the model (ADR 0029). A nurse is waiting, so the budget is short: one
/// attempt is cut at <see cref="AiResilience.AttemptTimeout"/>, the whole call at <see cref="AiResilience.TotalTimeout"/>.
/// Rate limits and server errors are retried with jittered exponential backoff, honouring <c>Retry-After</c> when the
/// provider sends one; a <c>Retry-After</c> longer than <see cref="AiResilience.RetryAfterCap"/> is not waited for (the
/// nurse types instead). After repeated failures the breaker opens and calls fail at once until it half-opens.
/// The caller's cancellation always wins; every other failure ends as the gateway's fallback, never a guess.
/// </summary>
internal sealed class ResilientChatClient(IChatClient inner, AiResilience settings, TimeProvider time, AiResilience? photos = null) : DelegatingChatClient(inner)
{
    private readonly ResiliencePipeline _pipeline = Build(settings, time);

    /// <summary>A picture takes longer than a sentence, and its slow answers must not open the breaker of the other features (ADR 0051).</summary>
    private readonly ResiliencePipeline _photos = Build(photos ?? settings, time);

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        var pipeline = list.Any(m => m.Contents.Any(c => c is DataContent)) ? _photos : _pipeline;
        return await pipeline.ExecuteAsync(
            async token => await base.GetResponseAsync(list, options, token), cancellationToken);
    }

    /// <summary>
    /// Streaming is not retried (part of an answer may already be on screen) and skips the breaker; it is bounded by the
    /// total timeout and the caller's token. Fixed-shape features do not stream: their answer is checked whole.
    /// </summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(settings.TotalTimeout);
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, limit.Token).WithCancellation(limit.Token))
        {
            yield return update;
        }
    }

    internal static ResiliencePipeline Build(AiResilience settings, TimeProvider time)
    {
        var builder = new ResiliencePipelineBuilder { TimeProvider = time }.AddTimeout(settings.TotalTimeout);
        if (settings.MaxRetries > 0)
        {
            builder.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = settings.MaxRetries,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = settings.BaseDelay,
                ShouldHandle = args => ValueTask.FromResult(ProviderError.Classify(args.Outcome.Exception) is { Transient: true } error
                    && (error.RetryAfter is null || error.RetryAfter <= settings.RetryAfterCap)),
                DelayGenerator = args => ValueTask.FromResult(ProviderError.Classify(args.Outcome.Exception).RetryAfter),
            });
        }

        return builder
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                MinimumThroughput = settings.BreakerMinimumCalls,
                SamplingDuration = TimeSpan.FromSeconds(60),
                BreakDuration = settings.BreakDuration,
                ShouldHandle = args => ValueTask.FromResult(ProviderError.Classify(args.Outcome.Exception).Transient),
            })
            .AddTimeout(settings.AttemptTimeout)
            .Build();
    }
}

/// <summary>Resilience settings (<c>Ai:Resilience:*</c>). Defaults suit a person waiting at the triage desk.</summary>
internal sealed record AiResilience
{
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public int MaxRetries { get; init; } = 2;

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan RetryAfterCap { get; init; } = TimeSpan.FromSeconds(5);

    public int BreakerMinimumCalls { get; init; } = 6;

    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>For a photo (ADR 0051): the person keys in paper forms, no patient waits.</summary>
    public AiResilience ForPhotos() => this with { AttemptTimeout = AttemptTimeout * 4, TotalTimeout = TotalTimeout * 2, MaxRetries = Math.Min(MaxRetries, 1) };
}

/// <summary>Whether a provider failure is worth retrying, and how long the provider asked us to wait.</summary>
internal readonly record struct ProviderError(bool Transient, TimeSpan? RetryAfter)
{
    public static ProviderError Classify(Exception? exception) => exception switch
    {
        ProviderFailure e => new(IsTransient(e.Status), e.RetryAfter),
        ClientResultException e when IsTransient(e.Status) => new(true, RetryAfterOf(e)),
        OperationCanceledException { InnerException: TimeoutException } => new(true, null), // the HTTP client's own timeout
        HttpRequestException { StatusCode: null } => new(true, null), // connection refused or reset
        HttpRequestException { StatusCode: { } status } => new(IsTransient((int)status), null),
        TimeoutRejectedException => new(true, null),
        _ => new(false, null),
    };

    private static bool IsTransient(int status) =>
        status is 0 or (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.TooManyRequests or >= 500;

    /// <summary>Reads <c>Retry-After</c> as seconds or as an HTTP date; a missing or unreadable header gives null.</summary>
    internal static TimeSpan? RetryAfterOf(ClientResultException exception)
    {
        if (exception.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var value) is not true || value is null)
        {
            return null;
        }

        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return TimeSpan.FromSeconds(seconds);
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? TimeSpan.FromTicks(Math.Max(0, (at - DateTimeOffset.UtcNow).Ticks))
            : null;
    }
}

/// <summary>A provider error with its status and wait only: the provider's error text can echo the request, so it is dropped.</summary>
internal sealed class ProviderFailure(int status, TimeSpan? retryAfter, string errorType)
    : Exception($"The AI provider failed: HTTP {status} ({errorType}).")
{
    public int Status => status;

    public TimeSpan? RetryAfter => retryAfter;
}

/// <summary>
/// Innermost layer over the real provider: replaces its exceptions with <see cref="ProviderFailure"/> before tracing or
/// logging can record their message, which may quote the (masked) request back.
/// </summary>
internal sealed class ProviderErrorScrubber(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
        catch (ClientResultException e)
        {
            throw new ProviderFailure(e.Status, ProviderError.RetryAfterOf(e), nameof(ClientResultException));
        }
        catch (HttpRequestException e)
        {
            throw new ProviderFailure((int?)e.StatusCode ?? 0, null, nameof(HttpRequestException));
        }
    }
}

/// <summary>
/// The same timeouts, retries and breaker for embeddings (ADR 0031), with its own breaker instance: a failing embedding
/// endpoint must not stop answers that need no new embedding, and the reverse.
/// </summary>
internal sealed class ResilientEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, AiResilience settings, TimeProvider time)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    private readonly ResiliencePipeline _pipeline = ResilientChatClient.Build(settings, time);

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = values as IReadOnlyList<string> ?? [.. values];
        return await _pipeline.ExecuteAsync(async token => await base.GenerateAsync(list, options, token), cancellationToken);
    }
}

/// <summary>Innermost over the real embedding endpoint: its error text can echo the input, so only status and wait survive.</summary>
internal sealed class EmbeddingErrorScrubber(IEmbeddingGenerator<string, Embedding<float>> inner)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GenerateAsync(values, options, cancellationToken);
        }
        catch (ClientResultException e)
        {
            throw new ProviderFailure(e.Status, ProviderError.RetryAfterOf(e), nameof(ClientResultException));
        }
        catch (HttpRequestException e)
        {
            throw new ProviderFailure((int?)e.StatusCode ?? 0, null, nameof(HttpRequestException));
        }
    }
}
