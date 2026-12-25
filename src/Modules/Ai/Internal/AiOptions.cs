using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using TriageHub.Modules.Ai.Contracts;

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

    /// <summary>Gemini's embedding model, asked for 768 numbers (its output_dimensionality); <c>Ai:Embedding:Model</c> changes it.</summary>
    public const string DefaultEmbeddingModel = "gemini-embedding-001";

    /// <summary>The vector size of the protocol index (<c>vector(768)</c>): every embedding model is asked for this many.</summary>
    public const int EmbeddingDimensions = 768;

    /// <summary>The embedding model in Live mode (<c>Ai:Embedding:Model</c>): an exact id, or an Azure AI Foundry deployment name.</summary>
    public string EmbeddingModel { get; init; } = DefaultEmbeddingModel;

    /// <summary>Paid-tier list price of the embedding model, for the cost estimate.</summary>
    public decimal EmbeddingUsdPerMillion { get; init; } = 0.15m;

    /// <summary>
    /// The model whose vectors this mode produces. Replay and Record use the local hashing embedder, so a recorded
    /// conversation (which holds the retrieved sources) replays exactly; only Live calls the provider's embedding model.
    /// </summary>
    public string EmbeddingModelFor() => Mode == AiMode.Live ? EmbeddingModel : Protocol.HashingEmbeddingGenerator.ModelId;

    /// <summary>Longest input sent to a model (characters); longer input falls back, so one request cannot burn the budget.</summary>
    public int MaxInputChars { get; init; } = 4000;

    /// <summary>A feature with no switch row at a site is on (true) or off.</summary>
    public bool FeaturesOnByDefault { get; init; }

    /// <summary>
    /// The browser's microphone in voice entry (ADR 0048), off by default. Some browsers send the sound to their maker, so it
    /// is for demo data until the hospital approves a provider. Typing or pasting the sentence works without it.
    /// </summary>
    public bool VoiceMicrophone { get; init; }

    /// <summary>
    /// A model as second reader of voice entry (ADR 0048), off by default: on typed sentences the rules in code alone gave no
    /// wrong value either and left fewer readings empty (docs/evals/voice-vitals.md).
    /// </summary>
    public bool VoiceModel { get; init; }

    /// <summary>
    /// Photos of paper forms may go to the model (ADR 0051), off by default and beside the switch per hospital: code cannot mask
    /// a picture, so this is for made-up forms until the hospital approves a provider.
    /// </summary>
    public bool PaperPhotos { get; init; }

    /// <summary>A photo costs far more tokens than a sentence, and a pile has many forms, so the caps are its own.</summary>
    public (long User, long Feature) PhotoTokensPerDay { get; init; } = (200_000, 1_000_000);

    /// <summary>Daily token cap per person per feature at a site (IST day).</summary>
    public long UserTokensPerDay { get; init; } = 20_000;

    /// <summary>Daily token cap per feature at a site, all people together.</summary>
    public long FeatureTokensPerDay { get; init; } = 200_000;

    /// <summary>Limits of one agent run (<c>Ai:Agent:*</c>).</summary>
    public AgentLimits Agent { get; init; } = new();

    /// <summary>The daily caps of a feature: an agent run is made for each patient of a sheet, so its caps are its own.</summary>
    public (long User, long Feature) TokensPerDay(string feature) => feature switch
    {
        AiFeatures.ShiftHandover => (Agent.UserTokensPerDay, Agent.FeatureTokensPerDay),
        AiFeatures.PaperPhoto => PhotoTokensPerDay,
        _ => (UserTokensPerDay, FeatureTokensPerDay),
    };

    /// <summary>Paid-tier list prices used to estimate cost, even on the free tier, so the production bill is known in advance.</summary>
    public decimal InputUsdPerMillion { get; init; } = 0.30m;

    public decimal OutputUsdPerMillion { get; init; } = 2.50m;

    /// <summary>Where Record mode writes recordings (<c>Ai:RecordingsPath</c>); usually <c>src/Modules/Ai/Recordings</c>.</summary>
    public string? RecordingsPath { get; init; }

    public AiResilience Resilience { get; init; } = new();

    /// <summary>Live mode was asked for without a key, so the mode is Off.</summary>
    public bool KeyMissing { get; init; }

    public decimal EstimateCostUsd(long inputTokens, long outputTokens) =>
        Math.Round((inputTokens * InputUsdPerMillion + outputTokens * OutputUsdPerMillion) / 1_000_000m, 6);

    public decimal EstimateEmbeddingCostUsd(long inputTokens) => Math.Round(inputTokens * EmbeddingUsdPerMillion / 1_000_000m, 6);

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
            VoiceMicrophone = section.GetValue("VoiceMicrophone", false),
            VoiceModel = section.GetValue("VoiceModel", false),
            PaperPhotos = section.GetValue("PaperPhotos", false),
            PhotoTokensPerDay = (section.GetValue("Budget:PhotoUserTokensPerDay", 200_000L), section.GetValue("Budget:PhotoFeatureTokensPerDay", 1_000_000L)),
            UserTokensPerDay = section.GetValue("Budget:UserTokensPerDay", 20_000L),
            FeatureTokensPerDay = section.GetValue("Budget:FeatureTokensPerDay", 200_000L),
            InputUsdPerMillion = section.GetValue("Pricing:InputUsdPerMillion", 0.30m),
            OutputUsdPerMillion = section.GetValue("Pricing:OutputUsdPerMillion", 2.50m),
            RecordingsPath = section["RecordingsPath"],
            EmbeddingModel = section["Embedding:Model"] ?? DefaultEmbeddingModel,
            EmbeddingUsdPerMillion = section.GetValue("Pricing:EmbeddingUsdPerMillion", 0.15m),
            Resilience = ReadResilience(section.GetSection("Resilience")),
            Agent = ReadAgent(section.GetSection("Agent")),
        };
        foreach (var (key, model) in new[] { ("Ai:Model", options.Model), ("Ai:Embedding:Model", options.EmbeddingModel) })
        {
            if (string.IsNullOrWhiteSpace(model) || model.Contains("latest", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{key} must be an exact model id, never an alias such as 'latest' (ADR 0029).");
            }
        }

        return options;
    }

    /// <summary>Live with no key: AI is optional, so its features are off instead of failing on the first request.</summary>
    public AiOptions OffWithoutKey(IConfiguration configuration) =>
        Mode == AiMode.Live && string.IsNullOrWhiteSpace(ApiKey(configuration, Mode)) ? this with { Mode = AiMode.Off, KeyMissing = true } : this;

    private static AgentLimits ReadAgent(IConfigurationSection section)
    {
        var defaults = new AgentLimits();
        return new AgentLimits
        {
            MaxSteps = section.GetValue("MaxSteps", defaults.MaxSteps),
            MaxTokens = section.GetValue("MaxTokens", defaults.MaxTokens),
            TimeLimit = TimeSpan.FromSeconds(section.GetValue("TimeoutSeconds", defaults.TimeLimit.TotalSeconds)),
            UserTokensPerDay = section.GetValue("UserTokensPerDay", defaults.UserTokensPerDay),
            FeatureTokensPerDay = section.GetValue("FeatureTokensPerDay", defaults.FeatureTokensPerDay),
        };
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
        // A photo has up to 14 fields and 76 boxes to name.
        MaxOutputTokens = prompt.Feature == AiFeatures.PaperPhoto ? 2 * MaxOutputTokens : MaxOutputTokens,
        ResponseFormat = ChatResponseFormat.ForJsonSchema(
            System.Text.Json.JsonSerializer.SerializeToElement(prompt.Schema.Root), prompt.Feature.Replace('-', '_'), null),
    };
}

/// <summary>Limits of one agent run, and the daily caps of the feature that uses it.</summary>
internal sealed record AgentLimits
{
    /// <summary>Model calls in one run, a repair included: at most three reads, a repair and the answer, and one spare.</summary>
    public int MaxSteps { get; init; } = 6;

    /// <summary>Input and output tokens of one run together.</summary>
    public long MaxTokens { get; init; } = 12_000;

    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(45);

    public long UserTokensPerDay { get; init; } = 150_000;

    public long FeatureTokensPerDay { get; init; } = 600_000;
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
            .Use(inner => new ResilientChatClient(inner, options.Resilience, time, options.Resilience.ForPhotos()))
            .UseOpenTelemetry(sourceName: AiTelemetry.SourceName, configure: telemetry => telemetry.EnableSensitiveData = false)
            .Build();
    }

    /// <summary>
    /// The embedding generator for the mode: the local hashing embedder in Replay and Record (no key, deterministic), the
    /// provider's embedding endpoint in Live (same endpoint and key as chat), wrapped in the same resilience and tracing.
    /// </summary>
    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddings(AiOptions options, string? apiKey, TimeProvider time)
    {
        IEmbeddingGenerator<string, Embedding<float>> model = options.Mode switch
        {
            AiMode.Live => string.IsNullOrWhiteSpace(apiKey)
                ? throw new InvalidOperationException("Ai:Mode is Live but no key is configured (Ai:ApiKey).")
                : new OpenAIClient(
                        new ApiKeyCredential(apiKey),
                        ClientOptions(options))
                    .GetEmbeddingClient(options.EmbeddingModel)
                    .AsIEmbeddingGenerator(AiOptions.EmbeddingDimensions)
                    .AsBuilder()
                    .Use(inner => new EmbeddingErrorScrubber(inner))
                    .Build(),
            _ => new Protocol.HashingEmbeddingGenerator(),
        };
        if (options.Mode is AiMode.Off or AiMode.Replay or AiMode.Record)
        {
            return model;
        }

        return new EmbeddingGeneratorBuilder<string, Embedding<float>>(model)
            .Use(inner => new ResilientEmbeddingGenerator(inner, options.Resilience, time))
            .UseOpenTelemetry(sourceName: AiTelemetry.SourceName)
            .Build();
    }

    /// <summary>One attempt, our own time limit, and no redirect: the text goes to the address that is set, or nowhere (ASVS 15.3.2).</summary>
    private static OpenAIClientOptions ClientOptions(AiOptions options) => new()
    {
        Endpoint = options.Endpoint,
        RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
        NetworkTimeout = options.Resilience.TotalTimeout,
        Transport = new HttpClientPipelineTransport(NoRedirects),
    };

    // The pipeline's NetworkTimeout and Polly own the time limits, as with the SDK's own shared client.
    private static readonly HttpClient NoRedirects = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };

    private static IChatClient Provider(AiOptions options, string? apiKey) =>
        string.IsNullOrWhiteSpace(apiKey)
            ? throw new InvalidOperationException($"Ai:Mode is {options.Mode} but no key is configured (Ai:ApiKey, or the Keychain item '{Keychain.GeminiKeyService}' in Record mode).")
            // Polly owns the per-attempt cut; the SDK's own timeout is only a backstop at the whole-call limit.
            : new OpenAIClient(
                    new ApiKeyCredential(apiKey),
                    ClientOptions(options))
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
