using RssToInstapaper.Client.Feeds;

namespace RssToInstapaper.Client.Tests.Feeds;

public sealed class RelativeTimeClockTests
{
    [Fact]
    public async Task StartAsync_RaisesTickPeriodically_AndStopsCleanly()
    {
        using var clock = new RelativeTimeClock(TimeSpan.FromMilliseconds(15));
        var ticks = 0;
        var twoTicks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        clock.Tick += () =>
        {
            if (Interlocked.Increment(ref ticks) >= 2)
            {
                twoTicks.TrySetResult();
            }
        };

        await clock.StartAsync(CancellationToken.None);
        await twoTicks.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await clock.StopAsync(CancellationToken.None);

        var countAfterStop = Volatile.Read(ref ticks);
        await Task.Delay(50);

        countAfterStop.Should().BeGreaterThanOrEqualTo(2);
        Volatile.Read(ref ticks).Should().Be(countAfterStop);
    }

    [Fact]
    public void UtcNow_ReadsFromInjectedTimeProvider()
    {
        var fixedUtc = new DateTimeOffset(2026, 12, 21, 10, 30, 0, TimeSpan.Zero);
        using var clock = new RelativeTimeClock(TimeSpan.FromSeconds(30), new FixedTimeProvider(fixedUtc));

        clock.UtcNow.Should().Be(fixedUtc.UtcDateTime);
        clock.UtcNow.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveInterval_Throws(int seconds)
    {
        var act = () => new RelativeTimeClock(TimeSpan.FromSeconds(seconds));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
