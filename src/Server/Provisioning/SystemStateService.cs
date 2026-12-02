using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Persistence;

namespace RssToInstapaper.Server.Provisioning;

/// <summary>
/// Answers "has the first-run wizard been completed?" (specs/01-architecture-srs.md §2).
/// Backed by <c>AppSettings.IsProvisioned</c>; once true it is cached for the life of the process,
/// since an instance never becomes unprovisioned again.
/// </summary>
public interface ISystemStateService
{
    ValueTask<bool> IsProvisionedAsync(CancellationToken cancellationToken = default);

    /// <summary>Records that provisioning committed, so later checks skip the database.</summary>
    void MarkProvisioned();

    /// <summary>
    /// Serialises bootstrap attempts so two concurrent first-run submissions cannot both provision.
    /// Dispose the result to release.
    /// </summary>
    Task<IDisposable> AcquireBootstrapLockAsync(CancellationToken cancellationToken = default);
}

internal sealed class SystemStateService(IServiceScopeFactory scopeFactory) : ISystemStateService
{
    private readonly SemaphoreSlim _bootstrapLock = new(1, 1);
    private volatile bool _provisioned;

    public async ValueTask<bool> IsProvisionedAsync(CancellationToken cancellationToken = default)
    {
        if (_provisioned)
        {
            return true;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var provisioned = await db.AppSettings.AsNoTracking().AnyAsync(s => s.IsProvisioned, cancellationToken);

        if (provisioned)
        {
            _provisioned = true;
        }
        return provisioned;
    }

    public void MarkProvisioned() => _provisioned = true;

    public async Task<IDisposable> AcquireBootstrapLockAsync(CancellationToken cancellationToken = default)
    {
        await _bootstrapLock.WaitAsync(cancellationToken);
        return new Releaser(_bootstrapLock);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
