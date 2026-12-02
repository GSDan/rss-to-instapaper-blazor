using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RssToInstapaper.Server.Feeds;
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
            new FeedItemInfo(now.AddDays(-2), HasFullContent: true),
            new FeedItemInfo(now.AddDays(-40), HasFullContent: false),
            new FeedItemInfo(null, HasFullContent: false),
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
}
