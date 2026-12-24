using Microsoft.Extensions.Hosting;

namespace RssToInstapaper.Client.Feeds;

/// <summary>
/// App-wide client <see cref="IHostedService"/> that ticks every 30 seconds so
/// <see cref="RelativeTimeText"/> components stay current across all pages without per-page timers.
/// </summary>
public sealed class RelativeTimeClock : BackgroundService
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _interval;
    private readonly TimeProvider _timeProvider;

    public RelativeTimeClock()
        : this(DefaultInterval, TimeProvider.System)
    {
    }

    public RelativeTimeClock(TimeSpan interval, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        _interval = interval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event Action? Tick;

    public DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Tick?.Invoke();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // host shutting down
        }
    }
}
