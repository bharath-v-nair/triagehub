using System.Collections.Concurrent;

namespace TriageHub.Modules.Identity.Internal;

/// <summary>
/// Limits guessing at the six-digit code of a waiting screen (T27): after 10 wrong codes in 15 minutes, the life of a code, a person
/// waits. In the memory of the one server, like <c>RateLimits</c>; a restart forgets it.
/// </summary>
internal sealed class WrongCodes(TimeProvider time)
{
    public const int Limit = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _wrong = new();

    /// <summary>Counts a try before its answer is known, so that many tries at once cannot pass. False: the person has to wait.</summary>
    public bool TryStart(Guid staffId)
    {
        var tries = _wrong.GetOrAdd(staffId, _ => new());
        lock (tries)
        {
            var now = time.GetUtcNow();
            while (tries.TryPeek(out var oldest) && now - oldest >= Window)
            {
                tries.Dequeue();
            }

            if (tries.Count >= Limit)
            {
                return false;
            }

            tries.Enqueue(now);
            return true;
        }
    }

    /// <summary>The code was right: that try does not count, and the wrong ones before it still do.</summary>
    public void Right(Guid staffId)
    {
        if (_wrong.TryGetValue(staffId, out var tries))
        {
            lock (tries)
            {
                tries.TryDequeue(out _);
            }
        }
    }
}
