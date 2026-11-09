namespace TriageHub.BuildingBlocks.Platform;

/// <summary>Open live-update (SignalR) connections on this API instance, for the ops view (S7). The host's hub implements it.</summary>
public interface ILiveConnectionCount
{
    int Count { get; }
}
