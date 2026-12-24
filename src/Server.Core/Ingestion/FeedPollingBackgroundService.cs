using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Ingestion;

/// <summary>
/// Every tick: polls feeds that are due, pushes articles that are due, then refreshes feed health
/// (specs/01-architecture-srs.md §3). Work is spread over a bounded channel with limited concurrency, and each
/// unit of work uses its own scope and <see cref="AppDbContext"/>.
/// </summary>
public sealed class FeedPollingBackgroundService(
    IServiceScopeFactory scopes,
    FeedSyncTracker syncTracker,
    TimeProvider clock,
    IOptions<IngestionOptions> options,
    ILogger<FeedPollingBackgroundService> logger) : BackgroundService
{
    private readonly IngestionOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.TickInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunTickAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Ingestion tick failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    internal async Task RunTickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        List<Guid> dueFeeds;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dueFeeds = await db.FeedSubscriptions.Where(f => !f.IsPaused && f.NextPollUtc <= now).Select(f => f.Id).ToListAsync(ct);
        }
        // A feed counts as syncing until its articles are pushed and its health refreshed too, so the dashboard
        // sees the new timestamps, counts and badge together.
        var syncing = dueFeeds.Select(syncTracker.Begin).ToList();
        try
        {
            await PollPushAndRefreshAsync(dueFeeds, now, ct);
        }
        finally
        {
            syncing.ForEach(s => s.Dispose());
        }
    }

    private async Task PollPushAndRefreshAsync(List<Guid> dueFeeds, DateTime now, CancellationToken ct)
    {
        await RunBoundedAsync(dueFeeds, async (sp, id, token) =>
        {
            await sp.GetRequiredService<FeedPoller>().PollAsync(id, token);
        }, ct);

        List<Guid> usersWithWork;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            usersWithWork = await db.FeedArticles
                .Where(a => a.Status == SyncStatus.Pending
                    && !a.FeedSubscription.IsPaused
                    && (a.NextRetryUtc == null || a.NextRetryUtc <= now)
                    && a.FeedSubscription.User.EncryptedInstapaperAccessToken != null
                    && a.FeedSubscription.User.InstapaperBlockedReason == null)
                .Select(a => a.FeedSubscription.UserId)
                .Distinct()
                .ToListAsync(ct);
        }
        // Sequential per user (inside ArticlePusher), concurrent across users.
        await RunBoundedAsync(usersWithWork, (sp, id, token) => sp.GetRequiredService<ArticlePusher>().PushDueAsync(id, token), ct);

        await using (var scope = scopes.CreateAsyncScope())
        {
            await FeedHealth.RefreshAllAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct);
        }
    }

    private async Task RunBoundedAsync(
        IReadOnlyList<Guid> ids, Func<IServiceProvider, Guid, CancellationToken, Task> work, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(Math.Max(_options.Concurrency * 4, 1))
        {
            SingleWriter = true,
        });
        var producer = Task.Run(async () =>
        {
            try
            {
                foreach (var id in ids)
                {
                    await channel.Writer.WriteAsync(id, ct);
                }
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, CancellationToken.None);

        await Parallel.ForEachAsync(
            channel.Reader.ReadAllAsync(ct),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(_options.Concurrency, 1), CancellationToken = ct },
            async (id, token) =>
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await work(scope.ServiceProvider, id, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One bad feed or user must not stop the rest of the tick.
                    logger.LogError(ex, "Ingestion work for {Id} failed", id);
                }
            });

        await producer;
    }
}
