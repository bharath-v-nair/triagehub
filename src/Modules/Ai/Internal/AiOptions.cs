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

    public static AiOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Ai");
        var options = new AiOptions(
            Enum.Parse<AiMode>(section["Mode"] ?? nameof(AiMode.Off), ignoreCase: true),
            section["Provider"] ?? "gemini",
            new Uri(section["Endpoint"] ?? GeminiEndpoint),
            section["Model"] ?? DefaultModel,
            section.GetValue("MaxOutputTokens", 1024))
        {
            MaxInputChars = section.GetValue("MaxInputChars", 4000),
        };
        if (options.Model.Contains("latest", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(options.Model))
        {
            throw new InvalidOperationException("Ai:Model must be an exact model id, never an alias such as 'latest' (ADR 0029).");
        }

        return options;
    }

    /// <summary>The key is read only when the client is built and never kept on the options, so no log or dump can show it.</summary>
    public static string? ApiKey(IConfiguration configuration) => configuration["Ai:ApiKey"];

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
    /// <summary>The model client for the mode. Live needs a key; the OpenAI client's own retries are off (one retry policy, ours).</summary>
    public static IChatClient Create(AiOptions options, string? apiKey) => options.Mode switch
    {
        AiMode.Live when string.IsNullOrWhiteSpace(apiKey) =>
            throw new InvalidOperationException("Ai:Mode is Live but no Ai:ApiKey is configured."),
        AiMode.Live => new OpenAIClient(
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions { Endpoint = options.Endpoint, RetryPolicy = new ClientRetryPolicy(maxRetries: 0) })
            .GetChatClient(options.Model)
            .AsIChatClient(),
        _ => new NoModelChatClient(),
    };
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
