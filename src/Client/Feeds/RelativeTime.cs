namespace RssToInstapaper.Client.Feeds;

/// <summary>Informal relative times such as "2 hours ago" or "in a few seconds".</summary>
public static class RelativeTime
{
    public static string Format(DateTime whenUtc, DateTime nowUtc)
    {
        var diff = whenUtc - nowUtc;
        var future = diff > TimeSpan.Zero;
        var span = diff.Duration();

        if (span < TimeSpan.FromSeconds(45))
        {
            return future ? "in a few seconds" : "a few seconds ago";
        }

        var amount = span switch
        {
            _ when span < TimeSpan.FromSeconds(90) => "a minute",
            _ when span < TimeSpan.FromMinutes(45) => $"{Math.Round(span.TotalMinutes)} minutes",
            _ when span < TimeSpan.FromMinutes(90) => "an hour",
            _ when span < TimeSpan.FromHours(22) => $"{Math.Round(span.TotalHours)} hours",
            _ when span < TimeSpan.FromHours(36) => "a day",
            _ when span < TimeSpan.FromDays(25) => $"{Math.Round(span.TotalDays)} days",
            _ when span < TimeSpan.FromDays(45) => "a month",
            _ when span < TimeSpan.FromDays(320) => $"{Math.Round(span.TotalDays / 30)} months",
            _ when span < TimeSpan.FromDays(548) => "a year",
            _ => $"{Math.Round(span.TotalDays / 365)} years",
        };
        return future ? $"in {amount}" : $"{amount} ago";
    }
}
