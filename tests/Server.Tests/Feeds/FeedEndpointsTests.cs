using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Feeds;

/// <summary>Feed endpoints (specs/03-api-contracts.md §4).</summary>
public sealed class FeedEndpointsTests : IAsyncLifetime, IDisposable
{
    private const string Url = "https://feeds.example.com/rss?token=abc";

    private readonly TestWebApplicationFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _factory.ProvisionAsync();
        await _factory.CreateUserAsync("reader");
        _client = _factory.CreateBrowserClient(out _);
        await LoginAsync(_client, "reader");
    }

    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose() => _factory.Dispose();

    private static async Task LoginAsync(HttpClient client, string username) =>
        (await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = username, Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Inspect_CountsItemsInsideTheBackfillWindowAndWarnsAboutMissingContent()
    {
        var now = DateTime.UtcNow;
        _factory.FeedFetcher.FetchAsync(default!, default).ReturnsForAnyArgs(new ParsedFeed("My Feed",
        [
            new FeedItemInfo { PublishedUtc = now.AddDays(-2), ContentHtml = "<p>x</p>" },
            new FeedItemInfo { PublishedUtc = now.AddDays(-40) },
            new FeedItemInfo(),
        ]));

        var response = await _client.PostAsJsonAsync("/api/feeds/inspect",
            new InspectFeedRequest { FeedUrl = Url, BackfillValue = 1, BackfillUnit = BackfillUnit.Weeks });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<InspectFeedResponse>())!;
        result.Title.Should().Be("My Feed");
        result.TotalItemsInFeed.Should().Be(3);
        result.ItemsMatchingBackfill.Should().Be(2, "the undated item is kept, the 40-day-old one is outside one week");
        result.HasFullContentBodies.Should().BeFalse();
        result.ItemsMissingContentCount.Should().Be(2);
        result.Warning.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Inspect_UnreadableFeed_Returns422WithMessage()
    {
        _factory.FeedFetcher.FetchAsync(default!, default).ThrowsAsyncForAnyArgs(new FeedFetchException("The feed could not be reached."));

        var response = await _client.PostAsJsonAsync("/api/feeds/inspect", new InspectFeedRequest { FeedUrl = Url });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("The feed could not be reached.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/feed")]
    public async Task Inspect_RejectsNonHttpUrls_WithoutFetching(string url)
    {
        var response = await _client.PostAsJsonAsync("/api/feeds/inspect", new InspectFeedRequest { FeedUrl = url });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!;
        problem.Errors.Should().ContainKey("feedUrl");
        await _factory.FeedFetcher.DidNotReceiveWithAnyArgs().FetchAsync(default!, default);
    }

    [Fact]
    public async Task Create_StoresTheFeedForTheCallerAndComputesTheBackfillCutoff()
    {
        var response = await _client.PostAsJsonAsync("/api/feeds", new CreateFeedRequest
        {
            FeedUrl = Url, Title = "  My Feed ", PollIntervalMinutes = 120, PreferFeedContent = true,
            BackfillValue = 2, BackfillUnit = BackfillUnit.Weeks,
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!;
        dto.Title.Should().Be("My Feed");
        dto.HealthStatus.Should().Be("Healthy");
        response.Headers.Location!.ToString().Should().Be($"/api/feeds/{dto.Id}");

        await using var scope = _factory.Services.CreateAsyncScope();
        var feed = await scope.ServiceProvider.GetRequiredService<AppDbContext>().FeedSubscriptions.SingleAsync();
        feed.FeedUrl.Should().Be(Url);
        feed.PollIntervalMinutes.Should().Be(120);
        feed.PreferFeedContent.Should().BeTrue();
        feed.BackfillCutoffUtc.Should().BeCloseTo(DateTime.UtcNow.AddDays(-14), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Create_InvalidInput_Returns400WithFieldErrors()
    {
        var response = await _client.PostAsJsonAsync("/api/feeds", new CreateFeedRequest
        {
            FeedUrl = "nope", Title = " ", PollIntervalMinutes = 5, BackfillValue = 0,
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!;
        problem.Errors.Keys.Should().BeEquivalentTo("feedUrl", "title", "pollIntervalMinutes", "backfillValue");
    }

    [Fact]
    public async Task Create_SameUrlTwice_IsRejectedForTheSameUserOnly()
    {
        var request = new CreateFeedRequest { FeedUrl = Url, Title = "Feed" };
        (await _client.PostAsJsonAsync("/api/feeds", request)).StatusCode.Should().Be(HttpStatusCode.Created);

        var duplicate = await _client.PostAsJsonAsync("/api/feeds", request);
        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");
        (await other.PostAsJsonAsync("/api/feeds", request)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task List_ReturnsOnlyTheCallersFeeds()
    {
        await _client.PostAsJsonAsync("/api/feeds", new CreateFeedRequest { FeedUrl = Url, Title = "Mine" });
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");
        await other.PostAsJsonAsync("/api/feeds", new CreateFeedRequest { FeedUrl = "https://other.example.com/rss", Title = "Theirs" });

        var mine = (await _client.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!;
        var theirs = (await other.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!;

        mine.Select(f => f.Title).Should().Equal("Mine");
        theirs.Select(f => f.Title).Should().Equal("Theirs");
    }

    [Fact]
    public async Task Endpoints_RequireSignIn()
    {
        using var anonymous = _factory.CreateBrowserClient(out _);

        (await anonymous.GetAsync("/api/feeds")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- Manual sync -------------------------------------------------------------------------------------------

    private async Task<FeedSummaryDto> CreateFeedAsync(HttpClient client, string url = Url)
    {
        var response = await client.PostAsJsonAsync("/api/feeds", new CreateFeedRequest { FeedUrl = url, Title = "Feed" });
        return (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!;
    }

    private async Task SetNextPollAsync(Guid feedId, DateTime nextPollUtc)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.FeedSubscriptions.SingleAsync(f => f.Id == feedId)).NextPollUtc = nextPollUtc;
        await db.SaveChangesAsync();
    }

    private async Task<DateTime> NextPollAsync(Guid feedId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().FeedSubscriptions.SingleAsync(f => f.Id == feedId)).NextPollUtc;
    }

    private async Task<FeedSyncState> StateAsync(Guid feedId) =>
        (await _client.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!.Single(f => f.Id == feedId).SyncState;

    [Fact]
    public async Task SyncState_IsIdleWhenNotDue_ScheduledWhenDue_SyncingWhileTheWorkerRuns()
    {
        var feed = await CreateFeedAsync(_client);
        feed.SyncState.Should().Be(FeedSyncState.Scheduled, "a new feed is due straight away");

        await SetNextPollAsync(feed.Id, DateTime.UtcNow.AddHours(1));
        (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Idle);

        await SetNextPollAsync(feed.Id, DateTime.UtcNow.AddSeconds(-1));
        (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Scheduled);

        using (_factory.Services.GetRequiredService<FeedSyncTracker>().Begin(feed.Id))
        {
            (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Syncing);
        }
        (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Scheduled);
    }

    [Fact]
    public async Task Sync_MakesTheFeedDueAtTheNextTick()
    {
        var feed = await CreateFeedAsync(_client);
        await SetNextPollAsync(feed.Id, DateTime.UtcNow.AddHours(1));

        var response = await _client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!.SyncState.Should().Be(FeedSyncState.Scheduled);
        (await NextPollAsync(feed.Id)).Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Sync_WhileSyncing_ChangesNothing()
    {
        var feed = await CreateFeedAsync(_client);
        var later = DateTime.UtcNow.AddHours(1);
        await SetNextPollAsync(feed.Id, later);

        using (_factory.Services.GetRequiredService<FeedSyncTracker>().Begin(feed.Id))
        {
            var response = await _client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null);

            (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!.SyncState.Should().Be(FeedSyncState.Syncing);
        }
        (await NextPollAsync(feed.Id)).Should().Be(later);
    }

    [Fact]
    public async Task Sync_SomeoneElsesFeedOrUnknownFeed_Returns404()
    {
        var feed = await CreateFeedAsync(_client);
        await SetNextPollAsync(feed.Id, DateTime.UtcNow.AddHours(1));
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");

        (await other.PostAsync($"/api/feeds/{feed.Id}/sync", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/feeds/{Guid.NewGuid()}/sync", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await NextPollAsync(feed.Id)).Should().BeAfter(DateTime.UtcNow, "the owner's schedule was not touched");
    }

    [Fact]
    public async Task Favicon_ReturnsTheSitesIcon_LookedUpFromTheFeedUrl()
    {
        var feed = await CreateFeedAsync(_client);
        _factory.Favicons.GetAsync(default!, default).ReturnsForAnyArgs(new Favicon([0x89, 0x50, 0x4E, 0x47], "image/png"));

        var response = await _client.GetAsync($"/api/feeds/{feed.Id}/favicon");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal(0x89, 0x50, 0x4E, 0x47);
        response.Headers.CacheControl!.Private.Should().BeTrue();
        await _factory.Favicons.Received(1).GetAsync(Arg.Is<Uri>(u => u.ToString() == Url), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Favicon_NoneFound_Returns404()
    {
        var feed = await CreateFeedAsync(_client);
        _factory.Favicons.GetAsync(default!, default).ReturnsForAnyArgs((Favicon?)null);

        (await _client.GetAsync($"/api/feeds/{feed.Id}/favicon")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Favicon_OfSomeoneElsesFeed_Returns404_WithoutALookup()
    {
        var feed = await CreateFeedAsync(_client);
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");

        (await other.GetAsync($"/api/feeds/{feed.Id}/favicon")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await _factory.Favicons.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }

    [Fact]
    public async Task SyncState_SerializesAsAString()
    {
        await CreateFeedAsync(_client);

        (await _client.GetStringAsync("/api/feeds")).Should().Contain("\"syncState\":\"Scheduled\"");
    }

    // ---- Drill-down --------------------------------------------------------------------------------------------

    private async Task SeedArticlesAsync(Guid feedId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        db.FeedArticles.AddRange(
            new RssToInstapaper.Server.Persistence.Entities.FeedArticle { FeedSubscriptionId = feedId, ArticleDeduplicationHash = "Old", Title = "Old", PublishedUtc = now.AddDays(-3), Status = RssToInstapaper.Server.Persistence.Entities.SyncStatus.Pushed },
            new RssToInstapaper.Server.Persistence.Entities.FeedArticle { FeedSubscriptionId = feedId, ArticleDeduplicationHash = "New", Title = "New", PublishedUtc = now.AddDays(-1), Status = RssToInstapaper.Server.Persistence.Entities.SyncStatus.Failed, LastErrorMessage = "boom" },
            new RssToInstapaper.Server.Persistence.Entities.FeedArticle { FeedSubscriptionId = feedId, ArticleDeduplicationHash = "Backlog", Title = "Backlog", PublishedUtc = now.AddDays(-9), Status = RssToInstapaper.Server.Persistence.Entities.SyncStatus.SkippedBacklog });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Get_ReturnsTheFeed_AndHidesItFromOtherUsers()
    {
        var feed = await CreateFeedAsync(_client);
        (await _client.GetFromJsonAsync<FeedSummaryDto>($"/api/feeds/{feed.Id}"))!.Id.Should().Be(feed.Id);

        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");
        (await other.GetAsync($"/api/feeds/{feed.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Articles_AreNewestFirst_PagedAndFilterable()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);

        var all = (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?pageSize=2"))!;
        all.TotalCount.Should().Be(3);
        all.Items.Select(a => a.Title).Should().Equal("New", "Old");

        var second = (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?page=2&pageSize=2"))!;
        second.Items.Select(a => a.Title).Should().Equal("Backlog");

        var failed = (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?statusFilter=Failed"))!;
        failed.Items.Should().ContainSingle().Which.LastErrorMessage.Should().Be("boom");

        var skipped = (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?statusFilter=Skipped"))!;
        skipped.Items.Should().ContainSingle().Which.Status.Should().Be("SkippedBacklog");
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("statusFilter=Bogus")]
    public async Task Articles_InvalidQuery_Returns400(string query)
    {
        var feed = await CreateFeedAsync(_client);

        (await _client.GetAsync($"/api/feeds/{feed.Id}/articles?{query}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Articles_OfSomeoneElsesFeed_Returns404()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");

        (await other.GetAsync($"/api/feeds/{feed.Id}/articles")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- Delete ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_HidesTheFeed_ButKeepsTheRow()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);

        (await _client.DeleteAsync($"/api/feeds/{feed.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!.Should().BeEmpty();
        (await _client.GetAsync($"/api/feeds/{feed.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync($"/api/feeds/{feed.Id}/articles")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.DeleteAsync($"/api/feeds/{feed.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.FeedSubscriptions.IgnoreQueryFilters().SingleAsync(f => f.Id == feed.Id)).DeletedUtc.Should().NotBeNull();
        (await db.FeedArticles.IgnoreQueryFilters().CountAsync(a => a.FeedSubscriptionId == feed.Id)).Should().Be(3);
    }

    [Fact]
    public async Task Delete_SomeoneElsesFeed_Returns404_AndKeepsIt()
    {
        var feed = await CreateFeedAsync(_client);
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");

        (await other.DeleteAsync($"/api/feeds/{feed.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!.Should().ContainSingle();
    }

    [Fact]
    public async Task AddingADeletedFeedAgain_RevivesTheSameRecordWithItsHistory()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);
        await _client.DeleteAsync($"/api/feeds/{feed.Id}");

        var response = await _client.PostAsJsonAsync("/api/feeds",
            new CreateFeedRequest { FeedUrl = Url, Title = "Renamed", PollIntervalMinutes = 30 });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var revived = (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!;
        revived.Id.Should().Be(feed.Id);
        revived.Title.Should().Be("Renamed");
        revived.PollIntervalMinutes.Should().Be(30);
        revived.TotalArticlesTracked.Should().Be(2, "history is kept; skipped backlog is not counted");
        (await _client.GetFromJsonAsync<List<FeedSummaryDto>>("/api/feeds"))!.Should().ContainSingle();

        await using var scope = _factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<AppDbContext>().FeedSubscriptions.IgnoreQueryFilters().CountAsync()).Should().Be(1);
    }

    // ---- Edit --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Update_ChangesTitleIntervalAndContentOptions_ButNotTheUrl()
    {
        var feed = await CreateFeedAsync(_client);

        var response = await _client.PutAsJsonAsync($"/api/feeds/{feed.Id}", new UpdateFeedRequest
        {
            Title = "  Renamed  ", PollIntervalMinutes = 240, PreferFeedContent = true, FallbackToUrlIfContentMissing = false,
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = (await response.Content.ReadFromJsonAsync<FeedSummaryDto>())!;
        updated.Title.Should().Be("Renamed");
        updated.PollIntervalMinutes.Should().Be(240);
        updated.PreferFeedContent.Should().BeTrue();
        updated.FallbackToUrlIfContentMissing.Should().BeFalse();
        updated.FeedUrl.Should().Be(Url);
        (await _client.GetFromJsonAsync<FeedSummaryDto>($"/api/feeds/{feed.Id}"))!.Title.Should().Be("Renamed");
    }

    [Theory]
    [InlineData("", 60)]
    [InlineData("Ok", 5)]
    [InlineData("Ok", 5000)]
    public async Task Update_InvalidValues_Return400_AndChangeNothing(string title, int interval)
    {
        var feed = await CreateFeedAsync(_client);

        var response = await _client.PutAsJsonAsync($"/api/feeds/{feed.Id}",
            new UpdateFeedRequest { Title = title, PollIntervalMinutes = interval });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.GetFromJsonAsync<FeedSummaryDto>($"/api/feeds/{feed.Id}"))!.Title.Should().Be("Feed");
    }

    [Fact]
    public async Task Update_SomeoneElsesFeedOrUnknownFeed_Returns404()
    {
        var feed = await CreateFeedAsync(_client);
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");
        var request = new UpdateFeedRequest { Title = "Hijacked" };

        (await other.PutAsJsonAsync($"/api/feeds/{feed.Id}", request)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PutAsJsonAsync($"/api/feeds/{Guid.NewGuid()}", request)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetFromJsonAsync<FeedSummaryDto>($"/api/feeds/{feed.Id}"))!.Title.Should().Be("Feed");
    }

    // ---- Queue a skipped article ---------------------------------------------------------------------------------

    private async Task<Guid> ArticleIdAsync(Guid feedId, string title)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().FeedArticles
            .Where(a => a.FeedSubscriptionId == feedId && a.Title == title).Select(a => a.Id).SingleAsync();
    }

    [Fact]
    public async Task Queue_TurnsASkippedArticleIntoAPendingOne()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);
        var id = await ArticleIdAsync(feed.Id, "Backlog");
        await SetNextPollAsync(feed.Id, DateTime.UtcNow.AddHours(1));
        (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Idle);

        var response = await _client.PostAsync($"/api/feeds/{feed.Id}/articles/{id}/queue", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FeedArticleDto>())!.Status.Should().Be("Pending");
        (await StateAsync(feed.Id)).Should().Be(FeedSyncState.Scheduled, "the feed is made due for the next tick");
        var skipped = (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?statusFilter=Skipped"))!;
        skipped.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Queue_AnArticleThatIsNotSkipped_Returns409()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);
        var id = await ArticleIdAsync(feed.Id, "Old"); // Pushed

        (await _client.PostAsync($"/api/feeds/{feed.Id}/articles/{id}/queue", content: null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Queue_SomeoneElsesArticle_Returns404_AndChangesNothing()
    {
        var feed = await CreateFeedAsync(_client);
        await SeedArticlesAsync(feed.Id);
        var id = await ArticleIdAsync(feed.Id, "Backlog");
        await _factory.CreateUserAsync("other");
        using var other = _factory.CreateBrowserClient(out _);
        await LoginAsync(other, "other");

        (await other.PostAsync($"/api/feeds/{feed.Id}/articles/{id}/queue", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetFromJsonAsync<FeedArticlePage>($"/api/feeds/{feed.Id}/articles?statusFilter=Skipped"))!.Items.Should().ContainSingle();
    }
}
