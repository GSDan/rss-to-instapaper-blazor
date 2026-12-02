using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Feeds;

/// <summary>Feed management (specs/03-api-contracts.md §4). Every query is filtered by the caller's user id.</summary>
public static class FeedEndpoints
{
    public const string ContentWarning =
        "This feed does not provide full HTML content in <content:encoded> nodes. Articles will be ingested as summaries unless URL fallback is enabled.";

    public static IEndpointRouteBuilder MapFeedEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/feeds/inspect", InspectAsync).RequireAuthorization();
        app.MapPost("/api/feeds", CreateAsync).RequireAuthorization();
        app.MapGet("/api/feeds", ListAsync).RequireAuthorization();
        app.MapPost("/api/feeds/{id:guid}/sync", SyncAsync).RequireAuthorization();
        app.MapGet("/api/feeds/{id:guid}/favicon", FaviconAsync).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> InspectAsync(
        InspectFeedRequest request, IFeedFetcher fetcher, TimeProvider clock, CancellationToken ct)
    {
        var errors = ValidateUrlAndBackfill(request.FeedUrl, request.BackfillValue, request.BackfillUnit);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        ParsedFeed feed;
        try
        {
            feed = await fetcher.FetchAsync(new Uri(request.FeedUrl.Trim()), ct);
        }
        catch (FeedFetchException ex)
        {
            return TypedResults.Json(new { error = ex.Message }, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var cutoff = Backfill.Cutoff(clock.GetUtcNow().UtcDateTime, request.BackfillValue, request.BackfillUnit);
        var missing = feed.Items.Count(i => !i.HasFullContent);
        var matching = feed.Items.Count(i => i.PublishedUtc is null || i.PublishedUtc >= cutoff);
        var hasFull = feed.Items.Count > 0 && missing == 0;

        return TypedResults.Ok(new InspectFeedResponse(
            feed.Title, feed.Items.Count, matching, hasFull, missing, hasFull ? null : ContentWarning));
    }

    private static async Task<IResult> CreateAsync(
        CreateFeedRequest request,
        UserManager<ApplicationUser> userManager,
        AppDbContext db,
        TimeProvider clock,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var errors = ValidateUrlAndBackfill(request.FeedUrl, request.BackfillValue, request.BackfillUnit);
        var title = request.Title?.Trim() ?? string.Empty;
        if (title.Length == 0) errors["title"] = ["Title is required."];
        else if (title.Length > CreateFeedRequest.MaxTitleLength) errors["title"] = [$"Title must be at most {CreateFeedRequest.MaxTitleLength} characters."];
        if (request.PollIntervalMinutes is < FeedSubscription.MinPollIntervalMinutes or > FeedSubscription.MaxPollIntervalMinutes)
        {
            errors["pollIntervalMinutes"] =
                [$"Poll interval must be between {FeedSubscription.MinPollIntervalMinutes} and {FeedSubscription.MaxPollIntervalMinutes} minutes."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var url = request.FeedUrl.Trim();
        if (await db.FeedSubscriptions.AnyAsync(f => f.UserId == user.Id && f.FeedUrl == url, ct))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["feedUrl"] = ["You have already added this feed."],
            });
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var feed = new FeedSubscription
        {
            UserId = user.Id,
            Title = title,
            FeedUrl = url,
            PollIntervalMinutes = request.PollIntervalMinutes,
            PreferFeedContent = request.PreferFeedContent,
            FallbackToUrlIfContentMissing = request.FallbackToUrlIfContentMissing,
            BackfillCutoffUtc = Backfill.Cutoff(now, request.BackfillValue, request.BackfillUnit),
            CreatedUtc = now,
            NextPollUtc = now,
        };
        db.FeedSubscriptions.Add(feed);
        await db.SaveChangesAsync(ct);

        return TypedResults.Created($"/api/feeds/{feed.Id}", ToDto(feed, 0, 0, 0, FeedSyncState.Scheduled));
    }

    private static async Task<IResult> ListAsync(
        UserManager<ApplicationUser> userManager, AppDbContext db, FeedSyncTracker tracker, TimeProvider clock,
        HttpContext httpContext, CancellationToken ct)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await LoadSummariesAsync(db, tracker, clock, userId, feedId: null, ct));
    }

    /// <summary>Schedules the feed to sync at the next tick. A no-op while it is already syncing or already scheduled.</summary>
    private static async Task<IResult> SyncAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, FeedSyncTracker tracker, TimeProvider clock,
        HttpContext httpContext, CancellationToken ct)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        var feed = await db.FeedSubscriptions.SingleOrDefaultAsync(f => f.Id == id && f.UserId == userId, ct);
        if (feed is null)
        {
            return TypedResults.NotFound(); // also what another user's feed looks like
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (!tracker.IsSyncing(id) && feed.NextPollUtc > now)
        {
            feed.NextPollUtc = now;
            await db.SaveChangesAsync(ct);
        }

        var summary = (await LoadSummariesAsync(db, tracker, clock, userId, id, ct)).Single();
        return TypedResults.Accepted($"/api/feeds/{id}", summary);
    }

    /// <summary>The favicon of the feed's site (looked up by origin only). 404 for another user's feed or when there is none.</summary>
    private static async Task<IResult> FaviconAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, IFaviconService favicons,
        HttpContext httpContext, CancellationToken ct)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        var url = await db.FeedSubscriptions.AsNoTracking()
            .Where(f => f.Id == id && f.UserId == userId)
            .Select(f => f.FeedUrl)
            .SingleOrDefaultAsync(ct);
        if (url is null || !FeedFetcher.TryParseUrl(url, out var feedUrl)
            || await favicons.GetAsync(feedUrl, ct) is not { } icon)
        {
            return TypedResults.NotFound();
        }

        httpContext.Response.Headers.CacheControl = "private, max-age=86400";
        return TypedResults.File(icon.Data, icon.ContentType);
    }

    private static async Task<List<FeedSummaryDto>> LoadSummariesAsync(
        AppDbContext db, FeedSyncTracker tracker, TimeProvider clock, Guid userId, Guid? feedId, CancellationToken ct)
    {
        var rows = await db.FeedSubscriptions.AsNoTracking()
            .Where(f => f.UserId == userId && (feedId == null || f.Id == feedId))
            .OrderBy(f => f.CreatedUtc)
            .Select(f => new
            {
                Feed = f,
                Total = f.Articles.Count(a => a.Status != SyncStatus.SkippedBacklog),
                Pushed = f.Articles.Count(a => a.Status == SyncStatus.Pushed),
                Failed = f.Articles.Count(a => a.Status == SyncStatus.Failed),
            })
            .ToListAsync(ct);

        var now = clock.GetUtcNow().UtcDateTime;
        return rows.Select(r => ToDto(r.Feed, r.Total, r.Pushed, r.Failed, SyncStateOf(r.Feed, tracker, now))).ToList();
    }

    private static FeedSyncState SyncStateOf(FeedSubscription feed, FeedSyncTracker tracker, DateTime now) =>
        tracker.IsSyncing(feed.Id) ? FeedSyncState.Syncing
        : feed.NextPollUtc <= now ? FeedSyncState.Scheduled
        : FeedSyncState.Idle;

    private static FeedSummaryDto ToDto(FeedSubscription f, int total, int pushed, int failed, FeedSyncState syncState) => new()
    {
        Id = f.Id,
        Title = f.Title,
        FeedUrl = f.FeedUrl,
        PollIntervalMinutes = f.PollIntervalMinutes,
        PreferFeedContent = f.PreferFeedContent,
        FallbackToUrlIfContentMissing = f.FallbackToUrlIfContentMissing,
        HealthStatus = f.HealthStatus.ToString(),
        LastErrorMessage = f.LastErrorMessage,
        LastPolledUtc = f.LastPolledUtc,
        NextPollUtc = f.NextPollUtc,
        TotalArticlesTracked = total,
        PushedArticlesCount = pushed,
        FailedArticlesCount = failed,
        SyncState = syncState,
    };

    private static Dictionary<string, string[]> ValidateUrlAndBackfill(string? feedUrl, int value, BackfillUnit unit)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(feedUrl)) errors["feedUrl"] = ["Feed URL is required."];
        else if (feedUrl.Length > CreateFeedRequest.MaxUrlLength || !FeedFetcher.TryParseUrl(feedUrl, out _))
        {
            errors["feedUrl"] = ["Enter a full http(s) feed address."];
        }
        if (value is < 1 or > Backfill.MaxValue) errors["backfillValue"] = [$"Enter a number from 1 to {Backfill.MaxValue}."];
        if (!Enum.IsDefined(unit)) errors["backfillUnit"] = ["Choose days, weeks or months."];
        return errors;
    }
}
