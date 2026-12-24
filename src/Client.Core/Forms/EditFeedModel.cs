using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Forms;

/// <summary>"Edit feed" modal on the feed detail page.</summary>
public sealed class EditFeedModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["title"] = nameof(Title),
        ["pollIntervalMinutes"] = nameof(PollIntervalMinutes),
    };

    [Required(ErrorMessage = "Title is required.")]
    [MaxLength(CreateFeedRequest.MaxTitleLength, ErrorMessage = "Title is too long.")]
    public string Title { get; set; } = string.Empty;

    public int PollIntervalMinutes { get; set; } = 60;
    public bool PreferFeedContent { get; set; }
    public bool FallbackToUrlIfContentMissing { get; set; } = true;

    public static EditFeedModel From(FeedSummaryDto feed, FeedLimitsDto? limits = null)
    {
        var min = limits?.MinPollIntervalMinutes ?? 15;
        var max = limits?.MaxPollIntervalMinutes ?? 1440;
        var interval = Math.Clamp(feed.PollIntervalMinutes, min, max);

        return new()
        {
            Title = feed.Title,
            PollIntervalMinutes = interval,
            PreferFeedContent = feed.PreferFeedContent,
            FallbackToUrlIfContentMissing = feed.FallbackToUrlIfContentMissing,
        };
    }

    /// <summary>Poll intervals to offer: the allowed list, plus the feed's current one if it is within bounds and not listed.</summary>
    public IReadOnlyList<(int Minutes, string Label)> IntervalOptions(FeedLimitsDto? limits = null)
    {
        var min = limits?.MinPollIntervalMinutes ?? 15;
        var max = limits?.MaxPollIntervalMinutes ?? 1440;
        var options = AddFeedModel.AllowedPollIntervals(limits).ToList();
        if (PollIntervalMinutes >= min && PollIntervalMinutes <= max && options.All(o => o.Minutes != PollIntervalMinutes))
        {
            options.Add((PollIntervalMinutes, $"Every {PollIntervalMinutes} minutes"));
            options.Sort((a, b) => a.Minutes.CompareTo(b.Minutes));
        }
        return options;
    }

    public UpdateFeedRequest ToRequest() => new()
    {
        Title = Title.Trim(),
        PollIntervalMinutes = PollIntervalMinutes,
        PreferFeedContent = PreferFeedContent,
        FallbackToUrlIfContentMissing = FallbackToUrlIfContentMissing,
    };
}
