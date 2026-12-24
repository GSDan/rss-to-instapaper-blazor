using System.Collections.Concurrent;

namespace RssToInstapaper.Server.Feeds;

/// <summary>Serializes feed activation (add, revive, resume) per user so concurrent requests cannot race past <c>MaxActiveFeeds</c>.</summary>
public sealed class FeedActivationLock
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public async ValueTask<IDisposable> AcquireAsync(Guid userId, CancellationToken ct)
    {
        var semaphore = _locks.GetOrAdd(userId, static _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);
        return new Lease(semaphore);
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }
}
