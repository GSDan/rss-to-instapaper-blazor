namespace RssToInstapaper.Server.Ingestion;

/// <summary>Background ingestion settings, bound from <c>Ingestion</c> (specs/01-architecture-srs.md §3).</summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    /// <summary>How often the worker looks for feeds to poll and articles to push.</summary>
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Feeds polled, and users pushed for, at the same time.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>Pause between two pushes for the same user, to stay clear of Instapaper's rate limits.</summary>
    public TimeSpan PushDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound per user per tick, so a large backfill can't hold one tick for minutes.</summary>
    public int MaxPushesPerUserPerTick { get; set; } = 50;
}
