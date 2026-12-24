using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Server.Tests.Ingestion;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Feeds;

/// <summary>Feed limits, pausing, and manual sync policies (specs/07-extensibility.md §3, specs/05-testing-strategy.md Module M).</summary>
public sealed class FeedLimitsTests
{
    private sealed class MutableFeedLimitsService(UserFeedLimits initial) : IFeedLimitsService
    {
        public UserFeedLimits Current { get; set; } = initial;
        public Task<UserFeedLimits> GetLimitsAsync(Guid userId, CancellationToken ct) => Task.FromResult(Current);
    }

    private static async Task<(TestWebApplicationFactory Factory, HttpClient Client)> StartWithLimitsAsync(
        MutableFeedLimitsService limitsService, TimeProvider? clock = null)
    {
        var factory = new TestWebApplicationFactory(services =>
        {
            services.RemoveAll<IFeedLimitsService>();
            services.AddSingleton<IFeedLimitsService>(limitsService);
            if (clock is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            }
        });
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("reader");
        var client = factory.CreateBrowserClient(out _);
        (await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "reader", Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();
        return (factory, client);
    }

    private static CreateFeedRequest NewFeedRequest(string url, string title = "Feed", int intervalMinutes = 60) => new()
    {
        FeedUrl = url,
        Title = title,
        PollIntervalMinutes = intervalMinutes,
    };

    [Fact]
    public async Task ConfiguredFeedLimitsService_DefaultsToUnlimited_AndNormalizesBounds()
    {
        var defaults = new ConfiguredFeedLimitsService(Options.Create(new FeedLimitsOptions()));
        (await defaults.GetLimitsAsync(Guid.NewGuid(), default)).Should().Be(UserFeedLimits.Unlimited);

        var clamped = new ConfiguredFeedLimitsService(Options.Create(new FeedLimitsOptions
        {
            MaxActiveFeeds = -3,
            MinPollIntervalMinutes = 5,
            MaxPollIntervalMinutes = 10,
            AllowManualSync = false,
            ManualSyncCooldown = TimeSpan.FromMinutes(15),
        }));
        var effective = await clamped.GetLimitsAsync(Guid.NewGuid(), default);
        effective.MaxActiveFeeds.Should().Be(0);
        effective.MinPollIntervalMinutes.Should().Be(15);
        effective.MaxPollIntervalMinutes.Should().Be(15);
        effective.AllowManualSync.Should().BeFalse();
        effective.ManualSyncCooldown.Should().BeNull("cooldown is cleared when manual sync is disabled");
    }

    [Fact]
    public async Task Me_ReturnsEffectiveFeedLimitsFromService()
    {
        var limits = new MutableFeedLimitsService(new UserFeedLimits(
            MaxActiveFeeds: 3,
            MinPollIntervalMinutes: 360,
            MaxPollIntervalMinutes: 1440,
            AllowManualSync: true,
            ManualSyncCooldown: TimeSpan.FromMinutes(30)));
        var (factory, client) = await StartWithLimitsAsync(limits);
        using var _ = factory;

        var me = (await client.GetFromJsonAsync<MeResponse>("/api/auth/me"))!;

        me.FeedLimits.Should().Be(new FeedLimitsDto
        {
            MaxActiveFeeds = 3,
            MinPollIntervalMinutes = 360,
            MaxPollIntervalMinutes = 1440,
            AllowManualSync = true,
            ManualSyncCooldownSeconds = 1800,
        });
    }

    [Fact]
    public async Task MaxActiveFeeds_BlocksCreateAndInspect_AndFreesSlotOnPauseOrDelete()
    {
        var limits = new MutableFeedLimitsService(UserFeedLimits.Unlimited with { MaxActiveFeeds = 2 });
        var (factory, client) = await StartWithLimitsAsync(limits);
        using var _ = factory;

        var first = (await (await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://a.example/rss", "A"))).Content.ReadFromJsonAsync<FeedSummaryDto>())!;
        var second = (await (await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://b.example/rss", "B"))).Content.ReadFromJsonAsync<FeedSummaryDto>())!;

        // Inspect is rejected before fetching when at capacity.
        factory.FeedFetcher.ClearReceivedCalls();
        var inspectAtCap = await client.PostAsJsonAsync("/api/feeds/inspect", new InspectFeedRequest { FeedUrl = "https://c.example/rss" });
        inspectAtCap.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await inspectAtCap.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.FeedLimitProblemType);
        await factory.FeedFetcher.DidNotReceiveWithAnyArgs().FetchAsync(default!, default);

        // Create is also rejected at capacity.
        var createAtCap = await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://c.example/rss", "C"));
        createAtCap.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await createAtCap.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.FeedLimitProblemType);

        // Pausing a feed frees a slot.
        var pauseResponse = await client.PostAsync($"/api/feeds/{first.Id}/pause", content: null);
        pauseResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await pauseResponse.Content.ReadFromJsonAsync<FeedSummaryDto>())!.IsPaused.Should().BeTrue();

        var thirdResponse = await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://c.example/rss", "C"));
        thirdResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        // Resuming the paused feed fails while at capacity.
        var resumeAtCap = await client.PostAsync($"/api/feeds/{first.Id}/resume", content: null);
        resumeAtCap.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await resumeAtCap.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.FeedLimitProblemType);

        // Deleting an active feed frees a slot for resuming.
        (await client.DeleteAsync($"/api/feeds/{second.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Reviving the deleted feed works only while under capacity: resume first so we hit cap again, then verify revive is blocked.
        var resumed = await client.PostAsync($"/api/feeds/{first.Id}/resume", content: null);
        resumed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resumed.Content.ReadFromJsonAsync<FeedSummaryDto>())!.IsPaused.Should().BeFalse();

        var reviveAtCap = await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://b.example/rss", "B revived"));
        reviveAtCap.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reviveAtCap.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.FeedLimitProblemType);

        // Pausing one lets the soft-deleted feed revive as active (IsPaused == false).
        (await client.PostAsync($"/api/feeds/{first.Id}/pause", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var revived = await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://b.example/rss", "B revived"));
        revived.StatusCode.Should().Be(HttpStatusCode.Created);
        var revivedDto = (await revived.Content.ReadFromJsonAsync<FeedSummaryDto>())!;
        revivedDto.Id.Should().Be(second.Id);
        revivedDto.IsPaused.Should().BeFalse();
    }

    [Fact]
    public async Task PauseAndResume_AreIdempotent_EnforceTenancy_AndBlockManualSyncWhilePaused()
    {
        var limits = new MutableFeedLimitsService(UserFeedLimits.Unlimited);
        var (factory, client) = await StartWithLimitsAsync(limits);
        using var factoryScope = factory;

        var feed = (await (await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://a.example/rss", "A"))).Content.ReadFromJsonAsync<FeedSummaryDto>())!;

        (await client.PostAsync($"/api/feeds/{feed.Id}/pause", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/feeds/{feed.Id}/pause", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Manual sync of a paused feed is rejected with 409.
        (await client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Another user cannot pause or resume someone else's feed.
        await factory.CreateUserAsync("other");
        var otherClient = factory.CreateBrowserClient(out _);
        (await otherClient.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "other", Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();
        (await otherClient.PostAsync($"/api/feeds/{feed.Id}/resume", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherClient.PostAsync($"/api/feeds/{feed.Id}/pause", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Idempotent resume when already active.
        (await client.PostAsync($"/api/feeds/{feed.Id}/resume", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/feeds/{feed.Id}/resume", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task PollIntervalLimits_AreEnforcedOnCreateAndUpdate()
    {
        var limits = new MutableFeedLimitsService(UserFeedLimits.Unlimited with { MinPollIntervalMinutes = 360, MaxPollIntervalMinutes = 720 });
        var (factory, client) = await StartWithLimitsAsync(limits);
        using var _ = factory;

        var tooFast = await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://a.example/rss", "A", intervalMinutes: 60));
        tooFast.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooFast.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Should().ContainKey("pollIntervalMinutes");

        var created = (await (await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://a.example/rss", "A", intervalMinutes: 360)))
            .Content.ReadFromJsonAsync<FeedSummaryDto>())!;

        var editTooSlow = await client.PutAsJsonAsync($"/api/feeds/{created.Id}", new UpdateFeedRequest { Title = "A", PollIntervalMinutes = 1440 });
        editTooSlow.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await editTooSlow.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Should().ContainKey("pollIntervalMinutes");

        var editValid = await client.PutAsJsonAsync($"/api/feeds/{created.Id}", new UpdateFeedRequest { Title = "A2", PollIntervalMinutes = 720 });
        editValid.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ManualSync_EnforcesAllowManualSyncAndCooldown()
    {
        var clock = new FakeClock(DateTime.UtcNow);
        var limits = new MutableFeedLimitsService(UserFeedLimits.Unlimited with { AllowManualSync = false });
        var (factory, client) = await StartWithLimitsAsync(limits, clock);
        using var _ = factory;

        var feed = (await (await client.PostAsJsonAsync("/api/feeds", NewFeedRequest("https://a.example/rss", "A"))).Content.ReadFromJsonAsync<FeedSummaryDto>())!;

        // Simulate the feed having finished its initial poll and now waiting for its next interval.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.FeedSubscriptions.SingleAsync(f => f.Id == feed.Id);
            row.LastPolledUtc = clock.GetUtcNow().UtcDateTime;
            row.NextPollUtc = clock.GetUtcNow().UtcDateTime.AddHours(1);
            await db.SaveChangesAsync();
        }

        // Disabled manual sync returns 403.
        var disabled = await client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null);
        disabled.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await disabled.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.ManualSyncDisabledProblemType);

        // Cooldown active returns 429 with Retry-After.
        limits.Current = UserFeedLimits.Unlimited with { AllowManualSync = true, ManualSyncCooldown = TimeSpan.FromMinutes(15) };
        clock.Advance(TimeSpan.FromMinutes(5));
        var coolingDown = await client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null);
        coolingDown.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await coolingDown.Content.ReadFromJsonAsync<ProblemDetails>())!.Type.Should().Be(FeedLimitContract.ManualSyncCooldownProblemType);
        coolingDown.Headers.RetryAfter?.Delta.Should().Be(TimeSpan.FromMinutes(10));

        // Once the cooldown elapses, manual sync succeeds.
        clock.Advance(TimeSpan.FromMinutes(10));
        var allowed = await client.PostAsync($"/api/feeds/{feed.Id}/sync", content: null);
        allowed.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }
}
