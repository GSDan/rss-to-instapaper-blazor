using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Client.Forms;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Tests.Forms;

public sealed class AddFeedModelTests
{
    private static List<ValidationResult> Validate(AddFeedModel model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }

    [Fact]
    public void RequiresUrlAndTitle()
    {
        Validate(new AddFeedModel()).SelectMany(r => r.MemberNames).Should().BeEquivalentTo(nameof(AddFeedModel.FeedUrl), nameof(AddFeedModel.Title));
    }

    [Fact]
    public void BackfillValue_MustBeInRange()
    {
        var model = new AddFeedModel { FeedUrl = "https://a.example/rss", Title = "t", BackfillValue = 0 };

        Validate(model).Should().ContainSingle().Which.MemberNames.Should().Contain(nameof(AddFeedModel.BackfillValue));
    }

    [Theory]
    [InlineData("https://a.example/rss", true)]
    [InlineData("  http://a.example/rss ", true)]
    [InlineData("a.example/rss", false)]
    [InlineData("ftp://a.example/rss", false)]
    public void HasInspectableUrl_OnlyForAbsoluteHttpUrls(string url, bool expected) =>
        new AddFeedModel { FeedUrl = url }.HasInspectableUrl.Should().Be(expected);

    [Fact]
    public void ToRequest_TrimsAndCopiesEveryField()
    {
        var request = new AddFeedModel
        {
            FeedUrl = " https://a.example/rss ", Title = " T ", PollIntervalMinutes = 30, PreferFeedContent = true,
            FallbackToUrlIfContentMissing = false, BackfillValue = 5, BackfillUnit = BackfillUnit.Days,
        }.ToRequest();

        request.Should().BeEquivalentTo(new CreateFeedRequest
        {
            FeedUrl = "https://a.example/rss", Title = "T", PollIntervalMinutes = 30, PreferFeedContent = true,
            FallbackToUrlIfContentMissing = false, BackfillValue = 5, BackfillUnit = BackfillUnit.Days,
        });
    }

    [Fact]
    public void PollIntervals_AreWithinTheServerRange() =>
        AddFeedModel.PollIntervals.Should().OnlyContain(p => p.Minutes >= 15 && p.Minutes <= 1440);

    [Fact]
    public void Mask_HidesPathAndQuery() =>
        FeedUrlMask.Mask("https://feeds.example.com/private/rss?token=secret").Should().Be("feeds.example.com/…");

    [Fact]
    public void AllowedPollIntervals_FiltersToUserLimits_AndPicksValidDefault()
    {
        var limits = new FeedLimitsDto { MinPollIntervalMinutes = 360, MaxPollIntervalMinutes = 720 };

        AddFeedModel.AllowedPollIntervals(limits).Select(p => p.Minutes).Should().Equal(360, 720);
        AddFeedModel.DefaultPollInterval(limits).Should().Be(360);
        AddFeedModel.ForLimits(limits).PollIntervalMinutes.Should().Be(360);
    }

    [Fact]
    public void AllowedPollIntervals_FallsBackToMinimumWhenNoPresetMatches()
    {
        var limits = new FeedLimitsDto { MinPollIntervalMinutes = 45, MaxPollIntervalMinutes = 50 };

        AddFeedModel.AllowedPollIntervals(limits).Should().ContainSingle(p => p.Minutes == 45);
        AddFeedModel.DefaultPollInterval(limits).Should().Be(45);
    }

    [Fact]
    public void EditFeedModel_ClampsStoredIntervalIntoLimits_AndFiltersOptions()
    {
        var feed = new FeedSummaryDto { Title = "Feed", PollIntervalMinutes = 15 };
        var limits = new FeedLimitsDto { MinPollIntervalMinutes = 360, MaxPollIntervalMinutes = 1440 };

        var model = EditFeedModel.From(feed, limits);

        model.PollIntervalMinutes.Should().Be(360);
        model.IntervalOptions(limits).Select(o => o.Minutes).Should().Equal(360, 720, 1440);
    }
}
