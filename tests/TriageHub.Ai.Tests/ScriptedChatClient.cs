using Microsoft.Extensions.AI;

namespace TriageHub.Ai.Tests;

/// <summary>A fake model: answers from a script (text or an exception) and keeps every message it was sent.</summary>
internal sealed class ScriptedChatClient(params object[] script) : IChatClient
{
    private readonly Queue<object> _script = new(script);

    public List<List<ChatMessage>> Calls { get; } = [];

    public string AllTextSent => string.Join("\n", Calls.SelectMany(c => c).Select(m => m.Text));

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls.Add([.. messages]);
        var next = _script.Count > 0 ? _script.Dequeue() : throw new InvalidOperationException("Script ran out.");
        return next is Exception ex
            ? Task.FromException<ChatResponse>(ex)
            : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, (string)next))
            {
                Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20 },
                ModelId = "fake-model-1",
            });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
