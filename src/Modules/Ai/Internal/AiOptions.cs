using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>How the AI module reaches a model.</summary>
internal enum AiMode
{
    /// <summary>No model: every call falls back to "enter manually". The default until a mode is chosen.</summary>
    Off,

    /// <summary>Calls the configured provider with the key from configuration (a secret store in production).</summary>
    Live,

    /// <summary>Answers from recordings shipped in the assembly: CI and the hosted demo. No key, no cost, no network.</summary>
    Replay,

    /// <summary>A developer's machine: calls the live model (key from configuration or the macOS Keychain) and writes recordings.</summary>
    Record,
}

/// <summary>
/// <c>Ai</c> configuration (ADR 0029). The provider is any OpenAI-compatible chat endpoint: Gemini's for the synthetic
/// pilot, Azure AI Foundry (Central India) in production; only <c>Endpoint</c>, <c>Model</c> and the key change.
/// </summary>
/// <param name="Model">An exact, pinned model id. An alias that moves (anything with "latest") is refused at start-up.</param>
internal sealed record AiOptions(AiMode Mode, string Provider, Uri Endpoint, string Model, int MaxOutputTokens)
{
    public const string GeminiEndpoint = "https://generativelanguage.googleapis.com/v1beta/openai/";
    public const string DefaultModel = "gemini-3.6-flash";

    /// <summary>Longest input sent to a model (characters); longer input falls back, so one request cannot burn the budget.</summary>
    public int MaxInputChars { get; init; } = 4000;

    /// <summary>A feature with no switch row at a site is on (true) or off.</summary>
    public bool FeaturesOnByDefault { get; init; }

    /// <summary>Daily token cap per person per feature at a site (IST day).</summary>
    public long UserTokensPerDay { get; init; } = 20_000;

    /// <summary>Daily token cap per feature at a site, all people together.</summary>
    public long FeatureTokensPerDay { get; init; } = 200_000;

    /// <summary>Paid-tier list prices used to estimate cost, even on the free tier, so the production bill is known in advance.</summary>
    public decimal InputUsdPerMillion { get; init; } = 0.30m;

    public decimal OutputUsdPerMillion { get; init; } = 2.50m;

    /// <summary>Where Record mode writes recordings (<c>Ai:RecordingsPath</c>); usually <c>src/Modules/Ai/Recordings</c>.</summary>
    public string? RecordingsPath { get; init; }

    public AiResilience Resilience { get; init; } = new();

    public decimal EstimateCostUsd(long inputTokens, long outputTokens) =>
        Math.Round((inputTokens * InputUsdPerMillion + outputTokens * OutputUsdPerMillion) / 1_000_000m, 6);

    public static AiOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Ai");
        var options = new AiOptions(
            Enum.Parse<AiMode>(section["Mode"] ?? nameof(AiMode.Off), ignoreCase: true),
            section["Provider"] ?? "gcp.gemini",
            new Uri(section["Endpoint"] ?? GeminiEndpoint),
            section["Model"] ?? DefaultModel,
            section.GetValue("MaxOutputTokens", 1024))
        {
            MaxInputChars = section.GetValue("MaxInputChars", 4000),
            FeaturesOnByDefault = section.GetValue("FeaturesOnByDefault", false),
            UserTokensPerDay = section.GetValue("Budget:UserTokensPerDay", 20_000L),
            FeatureTokensPerDay = section.GetValue("Budget:FeatureTokensPerDay", 200_000L),
            InputUsdPerMillion = section.GetValue("Pricing:InputUsdPerMillion", 0.30m),
            OutputUsdPerMillion = section.GetValue("Pricing:OutputUsdPerMillion", 2.50m),
            RecordingsPath = section["RecordingsPath"],
            Resilience = ReadResilience(section.GetSection("Resilience")),
        };
        if (options.Model.Contains("latest", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(options.Model))
        {
            throw new InvalidOperationException("Ai:Model must be an exact model id, never an alias such as 'latest' (ADR 0029).");
        }

        return options;
    }

    private static AiResilience ReadResilience(IConfigurationSection section)
    {
        var defaults = new AiResilience();
        TimeSpan Seconds(string key, TimeSpan fallback) => section[key] is { } value ? TimeSpan.FromSeconds(double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)) : fallback;
        return new AiResilience
        {
            AttemptTimeout = Seconds("AttemptTimeoutSeconds", defaults.AttemptTimeout),
            TotalTimeout = Seconds("TotalTimeoutSeconds", defaults.TotalTimeout),
            MaxRetries = section.GetValue("MaxRetries", defaults.MaxRetries),
            BaseDelay = Seconds("BaseDelaySeconds", defaults.BaseDelay),
            RetryAfterCap = Seconds("RetryAfterCapSeconds", defaults.RetryAfterCap),
            BreakerMinimumCalls = section.GetValue("BreakerMinimumCalls", defaults.BreakerMinimumCalls),
            BreakDuration = Seconds("BreakSeconds", defaults.BreakDuration),
        };
    }

    /// <summary>
    /// The key is read only when the client is built and never kept on the options, so no log or dump can show it. In
    /// Record mode with no configured key it comes from the macOS Keychain (<c>gemini-api-key</c>), if present.
    /// </summary>
    public static string? ApiKey(IConfiguration configuration, AiMode mode) =>
        configuration["Ai:ApiKey"] is { Length: > 0 } key ? key
        : mode == AiMode.Record ? Keychain.Read(Keychain.GeminiKeyService)
        : null;

    public ChatOptions ChatOptions(Prompt prompt) => new()
    {
        ModelId = Model,
        Temperature = 0,
        MaxOutputTokens = MaxOutputTokens,
        ResponseFormat = ChatResponseFormat.ForJsonSchema(
            System.Text.Json.JsonSerializer.SerializeToElement(prompt.Schema.Root), prompt.Feature.Replace('-', '_'), null),
    };
}

internal static class ModelClients
{
    /// <summary>
    /// The model client for the mode, wrapped (outside in) by the resilience pipeline and then OpenTelemetry, so each
    /// attempt is its own <c>chat</c> span under the gateway's span. The OpenAI client's own retries are off: one policy, ours.
    /// </summary>
    public static IChatClient Create(AiOptions options, string? apiKey, PromptCatalog prompts, TimeProvider time)
    {
        IChatClient model = options.Mode switch
        {
            AiMode.Off => new NoModelChatClient(),
            AiMode.Replay => new ReplayChatClient(prompts, ReplayChatClient.Embedded(typeof(ModelClients).Assembly)),
            AiMode.Live => Provider(options, apiKey),
            AiMode.Record => new RecordingChatClient(
                Provider(options, apiKey), prompts,
                options.RecordingsPath ?? throw new InvalidOperationException("Ai:Mode is Record but Ai:RecordingsPath is not set."),
                options.Model),
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };
        if (options.Mode == AiMode.Off)
        {
            return model;
        }

        return new ChatClientBuilder(model)
            .Use(inner => new ResilientChatClient(inner, options.Resilience, time))
            .UseOpenTelemetry(sourceName: AiTelemetry.SourceName, configure: telemetry => telemetry.EnableSensitiveData = false)
            .Build();
    }

    private static IChatClient Provider(AiOptions options, string? apiKey) =>
        string.IsNullOrWhiteSpace(apiKey)
            ? throw new InvalidOperationException($"Ai:Mode is {options.Mode} but no key is configured (Ai:ApiKey, or the Keychain item '{Keychain.GeminiKeyService}' in Record mode).")
            // Polly owns the per-attempt cut; the SDK's own timeout is only a backstop at the whole-call limit.
            : new OpenAIClient(
                    new ApiKeyCredential(apiKey),
                    new OpenAIClientOptions { Endpoint = options.Endpoint, RetryPolicy = new ClientRetryPolicy(maxRetries: 0), NetworkTimeout = options.Resilience.TotalTimeout })
                .GetChatClient(options.Model)
                .AsIChatClient()
                .AsBuilder()
                .Use(inner => new ProviderErrorScrubber(inner))
                .Build();
}

/// <summary>Mode Off: no model. The gateway answers "off" before reaching it; this is only a guard.</summary>
internal sealed class NoModelChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No AI model is configured (Ai:Mode is Off).");

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No AI model is configured (Ai:Mode is Off).");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
