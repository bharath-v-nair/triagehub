using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace TriageHub.Modules.Ai.Internal;

/// <summary>One recorded model turn: the masked conversation after the system prompt, and the model's answer.</summary>
internal sealed record RecordedTurn(IReadOnlyList<RecordedMessage> Messages, string Answer, long InputTokens, long OutputTokens);

internal sealed record RecordedMessage(string Role, string Text);

/// <summary>A recordings file, <c>Recordings/&lt;prompt id&gt;.json</c>: every turn recorded for one prompt version.</summary>
internal sealed record Recording(string PromptId, string Model, IReadOnlyList<RecordedTurn> Turns);

/// <summary>
/// The replay key (ADR 0029): prompt id plus a SHA-256 of the masked conversation. The prompt text is pinned by the
/// prompt lock, so the id stands for it; the input is hashed after masking, so a recording never holds an identifier.
/// </summary>
internal static class ReplayKey
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public static string For(string promptId, IEnumerable<RecordedMessage> messages)
    {
        var text = new StringBuilder(promptId).Append('\n');
        foreach (var message in messages)
        {
            text.Append(message.Role).Append(": ").Append(message.Text.Replace("\r\n", "\n")).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The prompt the conversation's system message belongs to, and the rest of the conversation.</summary>
    public static (Prompt Prompt, List<RecordedMessage> Conversation) Split(PromptCatalog prompts, IEnumerable<ChatMessage> messages)
    {
        var list = messages.ToList();
        var system = list.FirstOrDefault(m => m.Role == ChatRole.System)?.Text;
        var prompt = prompts.All.FirstOrDefault(p => p.Text == system)
            ?? throw new ReplayMissException("the conversation has no known prompt");
        return (prompt, [.. list.Where(m => m.Role != ChatRole.System).Select(m => new RecordedMessage(m.Role.Value, m.Text))]);
    }
}

/// <summary>Thrown when no recording matches. The gateway treats it like any provider failure: "enter by hand".</summary>
internal sealed class ReplayMissException(string reason) : Exception($"No recorded answer: {reason}.");

/// <summary>
/// Answers from recordings shipped in the assembly (<c>Recordings/*.json</c>). CI and the hosted demo run in this mode,
/// so they need no key and cost nothing. An unrecorded conversation fails, which the gateway turns into its fallback.
/// </summary>
internal sealed class ReplayChatClient : IChatClient
{
    private readonly PromptCatalog _prompts;
    private readonly Dictionary<string, RecordedTurn> _turns = new(StringComparer.Ordinal);

    public ReplayChatClient(PromptCatalog prompts, IEnumerable<Recording> recordings)
    {
        _prompts = prompts;
        foreach (var recording in recordings)
        {
            foreach (var turn in recording.Turns)
            {
                _turns[ReplayKey.For(recording.PromptId, turn.Messages)] = turn;
            }
        }
    }

    public static IReadOnlyList<Recording> Embedded(Assembly assembly) =>
    [
        .. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Recordings/", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                return JsonSerializer.Deserialize<Recording>(stream, ReplayKey.Json)
                    ?? throw new InvalidOperationException($"Recording {name} is empty.");
            }),
    ];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (prompt, rest) = ReplayKey.Split(_prompts, messages);
        if (!_turns.TryGetValue(ReplayKey.For(prompt.Id, rest), out var turn))
        {
            throw new ReplayMissException($"prompt {prompt.Id}");
        }

        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, turn.Answer))
        {
            ModelId = "replay",
            Usage = new UsageDetails { InputTokenCount = turn.InputTokens, OutputTokenCount = turn.OutputTokens },
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}

/// <summary>
/// Record mode (a developer's machine only): calls the live model and appends each successful turn to
/// <c>&lt;Ai:RecordingsPath&gt;/&lt;prompt id&gt;.json</c>, to be reviewed and committed as replay data. Only masked text is
/// written; the key is never written.
/// </summary>
internal sealed class RecordingChatClient(IChatClient inner, PromptCatalog prompts, string directory, string model) : DelegatingChatClient(inner)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var response = await base.GetResponseAsync(list, options, cancellationToken);
        var (prompt, rest) = ReplayKey.Split(prompts, list);
        var turn = new RecordedTurn(rest, response.Text, response.Usage?.InputTokenCount ?? 0, response.Usage?.OutputTokenCount ?? 0);

        await Gate.WaitAsync(cancellationToken);
        try
        {
            var path = Path.Combine(directory, prompt.Id + ".json");
            var existing = File.Exists(path)
                ? JsonSerializer.Deserialize<Recording>(await File.ReadAllTextAsync(path, cancellationToken), ReplayKey.Json)!
                : new Recording(prompt.Id, model, []);
            var key = ReplayKey.For(prompt.Id, rest);
            var turns = existing.Turns.Where(t => ReplayKey.For(prompt.Id, t.Messages) != key).Append(turn).ToList();
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(existing with { Model = model, Turns = turns }, ReplayKey.Json) + "\n", cancellationToken);
        }
        finally
        {
            Gate.Release();
        }

        return response;
    }
}

/// <summary>Reads a secret from the macOS Keychain, for Record mode on a developer's Mac. Null when absent; never logged.</summary>
internal static class Keychain
{
    public const string GeminiKeyService = "gemini-api-key";

    public static string? Read(string service)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/bin/security", ["find-generic-password", "-s", service, "-w"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return null;
            }

            var secret = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(5000);
            return process.ExitCode == 0 && secret.Length > 0 ? secret : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
