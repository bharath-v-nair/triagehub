using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.AI;
using TriageHub.Modules.Ai.Internal;

namespace TriageHub.Ai.Tests;

/// <summary>
/// A model behind a command: the conversation on stdin, the answer on stdout. A command takes one text, so the prompt,
/// the output schema (which the API sends beside the prompt) and the turns are joined. No token counts: the command's
/// own system text is in them.
/// </summary>
internal sealed class CommandModel(string command) : IChatClient
{
    public int Turns { get; private set; }

    /// <summary>What the script says about the last call on its error output; null when it says nothing.</summary>
    public CommandCost? LastCost { get; private set; }

    /// <summary>Why the command gave no answer; the gateway only logs that a call failed, so the run is stopped by this.</summary>
    public string? Fault { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var (prompt, _) = ReplayKey.Split(PromptCatalog.Embedded, list);
        var text = new StringBuilder(prompt.Text).Append("\n\nJSON schema of the answer:\n").Append(prompt.Schema.Root.ToJsonString());
        foreach (var message in list.Where(m => m.Role != ChatRole.System))
        {
            text.Append(message.Role == ChatRole.Assistant ? "\n\nYour earlier answer:\n" : "\n\n").Append(message.Text);
        }

        // A picture goes to the command as a file.
        var photo = list.SelectMany(m => m.Contents).OfType<DataContent>().LastOrDefault();
        var file = photo is null ? null : Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.jpg");
        if (file is not null)
        {
            await File.WriteAllBytesAsync(file, photo!.Data, cancellationToken);
        }

        // Long: a command starts slower than an API call, and the longest answer took 130 seconds.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var process = Process.Start(new ProcessStartInfo(command, file is null ? [] : [file]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        try
        {
            var answer = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.StandardInput.WriteAsync(text, limit.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token);
            Fault = process.ExitCode == 0 ? null : $"exit {process.ExitCode}: {await error}";
            Turns++;
            LastCost = CommandCost.Read(await error);
            return Fault is null ? new ChatResponse(new ChatMessage(ChatRole.Assistant, (await answer).Trim())) : throw new InvalidOperationException(Fault);
        }
        catch (OperationCanceledException)
        {
            Fault = "no answer in 5 minutes";
            throw;
        }
        finally
        {
            if (file is not null)
            {
                File.Delete(file);
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>Time and tokens of one call, as the command counted them: its own system text is in the tokens, its start is not in the time.</summary>
internal sealed record CommandCost(int DurationMs, long InputTokens, long OutputTokens)
{
    public static CommandCost? Read(string error)
    {
        var line = error.Split('\n').LastOrDefault(l => l.StartsWith('{'));
        return line is null ? null : System.Text.Json.JsonSerializer.Deserialize<CommandCost>(line, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    }
}
