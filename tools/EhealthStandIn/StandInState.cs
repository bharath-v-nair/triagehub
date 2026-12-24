using System.Text.Json.Nodes;

namespace TriageHub.EhealthStandIn;

/// <summary>How the stand-in behaves, switched from its page for the demo: answer, answer after 5 s, or 503.</summary>
public enum OutageMode
{
    Normal,
    Slow,
    Down,
}

/// <summary>A visit summary the stand-in accepted: its reference, TriageHub's summary id (the idempotency key) and the bundle.</summary>
public sealed record ReceivedSummary(string Id, string SummaryId, string Uhid, DateTimeOffset ReceivedAt, JsonObject Bundle);

/// <summary>
/// Everything the stand-in remembers, in memory only (a restart forgets it). Thread-safe: requests arrive in parallel.
/// Keeps the newest <see cref="MaxReceived"/> summaries so a long demo cannot fill the memory: the hosted one gives the stand-in
/// 48 MB, and its page shows every kept summary at once (500 of them ran out of memory after a big load).
/// </summary>
public sealed class StandInState
{
    public const int MaxReceived = 100;
    private readonly Lock _gate = new();
    private readonly List<ReceivedSummary> _received = [];
    private readonly List<string> _directoryTargets = [];
    private int _sequence;
    private volatile OutageMode _mode = OutageMode.Normal;

    public OutageMode Mode
    {
        get => _mode;
        set => _mode = value;
    }

    /// <summary>Directory requests that reached the stand-in, in any mode (a test counts retries and an open breaker with it).</summary>
    public int DirectoryCalls
    {
        get
        {
            lock (_gate)
            {
                return _directoryTargets.Count;
            }
        }
    }

    /// <summary>The path and query of each directory request, to show that no search text travels in a URL.</summary>
    public IReadOnlyList<string> DirectoryTargets
    {
        get
        {
            lock (_gate)
            {
                return [.. _directoryTargets];
            }
        }
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<ReceivedSummary> Received
    {
        get
        {
            lock (_gate)
            {
                return [.. Enumerable.Reverse(_received)];
            }
        }
    }

    public void CountDirectoryCall(string target)
    {
        lock (_gate)
        {
            _directoryTargets.Add(target);
        }
    }

    /// <summary>Records the bundle once per summary id; a resend returns the first record (Created is false).</summary>
    public (ReceivedSummary Summary, bool Created) Receive(string summaryId, string uhid, JsonObject bundle, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_received.FirstOrDefault(r => r.SummaryId == summaryId) is { } existing)
            {
                return (existing, false);
            }

            var id = $"ehk-{++_sequence:D6}";
            bundle["id"] = id;
            var summary = new ReceivedSummary(id, summaryId, uhid, now, bundle);
            _received.Add(summary);
            if (_received.Count > MaxReceived)
            {
                _received.RemoveAt(0);
            }

            return (summary, true);
        }
    }

    public ReceivedSummary? Find(string id)
    {
        lock (_gate)
        {
            return _received.FirstOrDefault(r => r.Id == id);
        }
    }
}
