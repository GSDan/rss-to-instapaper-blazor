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

    public static EditFeedModel From(FeedSummaryDto feed) => new()
    {
        Title = feed.Title,
        PollIntervalMinutes = feed.PollIntervalMinutes,
        PreferFeedContent = feed.PreferFeedContent,
        FallbackToUrlIfContentMissing = feed.FallbackToUrlIfContentMissing,
    };

    /// <summary>Poll intervals to offer: the standard list, plus the feed's current one if it is not in it.</summary>
    public IReadOnlyList<(int Minutes, string Label)> IntervalOptions()
    {
        var options = AddFeedModel.PollIntervals.ToList();
        if (options.All(o => o.Minutes != PollIntervalMinutes))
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
