using RssToInstapaper.Client.Feeds;
using RssToInstapaper.Client.Forms;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Tests.Feeds;

public sealed class ToastServiceTests
{
    [Fact]
    public void Show_SetsTheMessage_AndHideClearsIt_RaisingChanged()
    {
        var toasts = new ToastService();
        var changes = 0;
        toasts.Changed += () => changes++;

        toasts.Show("Feed added!");
        toasts.Message.Should().Be("Feed added!");

        toasts.Hide();
        toasts.Message.Should().BeNull();
        changes.Should().Be(2);
    }

    [Fact]
    public void Show_ReplacesAnEarlierMessage()
    {
        var toasts = new ToastService();

        toasts.Show("Changes saved");
        toasts.Show("Feed deleted");

        toasts.Message.Should().Be("Feed deleted");
    }

    [Fact]
    public void EditFeedModel_OffersTheCurrentIntervalEvenWhenItIsNotAStandardOne()
    {
        var model = EditFeedModel.From(new FeedSummaryDto { Title = "T", PollIntervalMinutes = 45 });

        model.IntervalOptions().Select(o => o.Minutes).Should().Contain(45).And.BeInAscendingOrder();
        model.ToRequest().PollIntervalMinutes.Should().Be(45);
    }
}
