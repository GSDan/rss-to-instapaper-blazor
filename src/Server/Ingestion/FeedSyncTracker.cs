using System.Collections.Concurrent;

namespace RssToInstapaper.Server.Ingestion;

/// <summary>Remembers which feeds the worker is polling right now, so the API can report "syncing". In memory only.</summary>
public sealed class FeedSyncTracker
{
    private readonly ConcurrentDictionary<Guid, byte> _active = new();

    public bool IsSyncing(Guid feedId) => _active.ContainsKey(feedId);

    /// <summary>Marks the feed as syncing until the returned scope is disposed.</summary>
    public IDisposable Begin(Guid feedId)
    {
        _active[feedId] = 0;
        return new Scope(this, feedId);
    }

    private sealed class Scope(FeedSyncTracker tracker, Guid feedId) : IDisposable
    {
        public void Dispose() => tracker._active.TryRemove(feedId, out _);
    }
}
