using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Ingestion;

/// <summary>Persisted retry schedule for transient push failures (specs/01-architecture-srs.md §4).</summary>
public static class IngestionRetryPolicy
{
    public const int MaxRetries = 3;
    private const double JitterFraction = 0.10;

    private static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(240)];

    /// <summary>Delay before retry <paramref name="retryNumber"/> (1..3), jittered by ±10%.</summary>
    /// <param name="jitter">A sample in [0, 1); 0.5 means no jitter.</param>
    public static TimeSpan DelayFor(int retryNumber, double jitter) =>
        Delays[retryNumber - 1] * (1 - JitterFraction + 2 * JitterFraction * jitter);

    /// <summary>
    /// Records a transient failure: schedules the next retry, or marks the article <see cref="SyncStatus.Failed"/>
    /// when the initial push and all retries are used up.
    /// </summary>
    public static void HandleTransientFailure(FeedArticle article, DateTime nowUtc, string message, Random? random = null)
    {
        article.LastErrorMessage = message;
        if (article.RetryCount >= MaxRetries)
        {
            article.Status = SyncStatus.Failed;
            article.NextRetryUtc = null;
            return;
        }

        article.RetryCount++;
        article.NextRetryUtc = nowUtc + DelayFor(article.RetryCount, (random ?? Random.Shared).NextDouble());
    }
}
