using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Forms;

/// <summary>"Add feed" modal on the dashboard.</summary>
public sealed class AddFeedModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["feedUrl"] = nameof(FeedUrl),
        ["title"] = nameof(Title),
        ["pollIntervalMinutes"] = nameof(PollIntervalMinutes),
        ["backfillValue"] = nameof(BackfillValue),
        ["backfillUnit"] = nameof(BackfillUnit),
    };

    /// <summary>Poll intervals offered in the modal (minutes); all within the server's 15..1440 range.</summary>
    public static readonly IReadOnlyList<(int Minutes, string Label)> PollIntervals =
    [
        (15, "Every 15 minutes"), (30, "Every 30 minutes"), (60, "Hourly"), (120, "Every 2 hours"),
        (360, "Every 6 hours"), (720, "Every 12 hours"), (1440, "Daily"),
    ];

    /// <summary>Poll intervals permitted by <paramref name="limits"/> (specs/07-extensibility.md §3.4).</summary>
    public static IReadOnlyList<(int Minutes, string Label)> AllowedPollIntervals(FeedLimitsDto? limits)
    {
        var min = limits?.MinPollIntervalMinutes ?? 15;
        var max = limits?.MaxPollIntervalMinutes ?? 1440;
        var filtered = PollIntervals.Where(p => p.Minutes >= min && p.Minutes <= max).ToList();
        if (filtered.Count == 0)
        {
            filtered.Add((min, $"Every {min} minutes"));
        }
        return filtered;
    }

    /// <summary>Default poll interval for a new feed, preferring 60 minutes when allowed.</summary>
    public static int DefaultPollInterval(FeedLimitsDto? limits)
    {
        var allowed = AllowedPollIntervals(limits);
        var preferred = allowed.FirstOrDefault(p => p.Minutes >= 60);
        return preferred != default ? preferred.Minutes : allowed[0].Minutes;
    }

    public static AddFeedModel ForLimits(FeedLimitsDto? limits) => new()
    {
        PollIntervalMinutes = DefaultPollInterval(limits),
    };

    [Required(ErrorMessage = "Feed URL is required.")]
    [MaxLength(CreateFeedRequest.MaxUrlLength, ErrorMessage = "Feed URL is too long.")]
    public string FeedUrl { get; set; } = string.Empty;

    [Required(ErrorMessage = "Title is required.")]
    [MaxLength(CreateFeedRequest.MaxTitleLength, ErrorMessage = "Title is too long.")]
    public string Title { get; set; } = string.Empty;

    public int PollIntervalMinutes { get; set; } = 60;

    [Range(1, Backfill.MaxValue, ErrorMessage = "Enter a number from 1 to 120.")]
    public int BackfillValue { get; set; } = Backfill.DefaultValue;

    public BackfillUnit BackfillUnit { get; set; } = Backfill.DefaultUnit;

    /// <summary>False = send URL only (Instapaper scrapes the page); true = push the feed's own content.</summary>
    public bool PreferFeedContent { get; set; }

    public bool FallbackToUrlIfContentMissing { get; set; } = true;

    /// <summary>True when the URL is an absolute http(s) address worth sending for inspection.</summary>
    public bool HasInspectableUrl =>
        Uri.TryCreate(FeedUrl.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    public InspectFeedRequest ToInspectRequest() =>
        new() { FeedUrl = FeedUrl.Trim(), BackfillValue = BackfillValue, BackfillUnit = BackfillUnit };

    public CreateFeedRequest ToRequest() => new()
    {
        FeedUrl = FeedUrl.Trim(),
        Title = Title.Trim(),
        PollIntervalMinutes = PollIntervalMinutes,
        PreferFeedContent = PreferFeedContent,
        FallbackToUrlIfContentMissing = FallbackToUrlIfContentMissing,
        BackfillValue = BackfillValue,
        BackfillUnit = BackfillUnit,
    };
}

/// <summary>Shows a feed address without its path and query, which commonly carry a private token.</summary>
public static class FeedUrlMask
{
    public static string Mask(string feedUrl) =>
        Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) ? $"{uri.Host}/…" : "…";
}
