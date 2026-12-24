using System.Globalization;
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
        app.MapGet("/api/feeds/{id:guid}", GetAsync).RequireAuthorization();
        app.MapGet("/api/feeds/{id:guid}/articles", ArticlesAsync).RequireAuthorization();
        app.MapPost("/api/feeds/{id:guid}/articles/{articleId:guid}/sync", SyncArticleAsync).RequireAuthorization();
        app.MapPut("/api/feeds/{id:guid}", UpdateAsync).RequireAuthorization();
        app.MapDelete("/api/feeds/{id:guid}", DeleteAsync).RequireAuthorization();
        app.MapPost("/api/feeds/{id:guid}/sync", SyncAsync).RequireAuthorization();
        app.MapPost("/api/feeds/{id:guid}/pause", PauseAsync).RequireAuthorization();
        app.MapPost("/api/feeds/{id:guid}/resume", ResumeAsync).RequireAuthorization();
        app.MapGet("/api/feeds/{id:guid}/favicon", FaviconAsync).RequireAuthorization();
        return app;
    }

    private const string DuplicateFeedMessage = "You have already added this feed.";

    /// <summary>The same address written differently (scheme/host case, default port, fragment) counts as the same feed.</summary>
    internal static string NormalizeUrl(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            ? uri.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped)
            : url.Trim();

    /// <summary>The caller's feed with this URL, deleted ones included; a live feed is preferred over a deleted one.</summary>
    private static async Task<FeedSubscription?> FindByUrlAsync(AppDbContext db, Guid userId, string url, CancellationToken ct)
    {
        var wanted = NormalizeUrl(url);
        var feeds = await db.FeedSubscriptions.IgnoreQueryFilters().Where(f => f.UserId == userId).ToListAsync(ct);
        return feeds.Where(f => NormalizeUrl(f.FeedUrl) == wanted)
            .OrderBy(f => f.DeletedUtc != null).ThenBy(f => f.CreatedUtc)
            .FirstOrDefault();
    }

    private static async Task<IResult> InspectAsync(
        InspectFeedRequest request, IFeedFetcher fetcher, UserManager<ApplicationUser> userManager, AppDbContext db,
        IFeedLimitsService feedLimits, TimeProvider clock, HttpContext httpContext, CancellationToken ct)
    {
        var errors = ValidateUrlAndBackfill(request.FeedUrl, request.BackfillValue, request.BackfillUnit);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Refuse a duplicate before fetching anything, so the user finds out as soon as they enter the address.
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }
        if (await FindByUrlAsync(db, userId, request.FeedUrl, ct) is { DeletedUtc: null })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["feedUrl"] = [DuplicateFeedMessage] });
        }

        var limits = (await feedLimits.GetLimitsAsync(userId, ct)).Normalize();
        if (limits.MaxActiveFeeds is { } maxActive && await CountActiveFeedsAsync(db, userId, ct) >= maxActive)
        {
            return FeedLimitReached(maxActive);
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
        IFeedLimitsService feedLimits,
        FeedActivationLock activationLock,
        FeedPoller poller,
        TimeProvider clock,
        FeedSyncTracker tracker,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var limits = (await feedLimits.GetLimitsAsync(user.Id, ct)).Normalize();
        var errors = ValidateUrlAndBackfill(request.FeedUrl, request.BackfillValue, request.BackfillUnit);
        var title = request.Title?.Trim() ?? string.Empty;
        if (title.Length == 0) errors["title"] = ["Title is required."];
        else if (title.Length > CreateFeedRequest.MaxTitleLength) errors["title"] = [$"Title must be at most {CreateFeedRequest.MaxTitleLength} characters."];
        if (request.PollIntervalMinutes < limits.MinPollIntervalMinutes || request.PollIntervalMinutes > limits.MaxPollIntervalMinutes)
        {
            errors["pollIntervalMinutes"] =
                [$"Poll interval must be between {limits.MinPollIntervalMinutes} and {limits.MaxPollIntervalMinutes} minutes."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var url = request.FeedUrl.Trim();
        var now = clock.GetUtcNow().UtcDateTime;
        FeedSubscription saved;
        using (await activationLock.AcquireAsync(user.Id, ct))
        {
            var existing = await FindByUrlAsync(db, user.Id, url, ct);
            if (existing is { DeletedUtc: null })
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["feedUrl"] = [DuplicateFeedMessage] });
            }

            if (limits.MaxActiveFeeds is { } maxActive && await CountActiveFeedsAsync(db, user.Id, ct) >= maxActive)
            {
                return FeedLimitReached(maxActive);
            }

            if (existing is not null)
            {
                // Re-adding a deleted feed revives its record (and its article history, so nothing is pushed twice).
                existing.DeletedUtc = null;
                existing.IsPaused = false;
                existing.Title = title;
                existing.PollIntervalMinutes = request.PollIntervalMinutes;
                existing.PreferFeedContent = request.PreferFeedContent;
                existing.FallbackToUrlIfContentMissing = request.FallbackToUrlIfContentMissing;
                existing.HealthStatus = FeedHealthStatus.Healthy;
                existing.LastErrorMessage = null;
                existing.ConsecutiveFailureCount = 0;
                existing.NextPollUtc = now.AddMinutes(existing.PollIntervalMinutes); // not due while we read it below
                await db.SaveChangesAsync(ct);
                saved = existing;
            }
            else
            {
                saved = new FeedSubscription
                {
                    UserId = user.Id,
                    Title = title,
                    FeedUrl = url,
                    PollIntervalMinutes = request.PollIntervalMinutes,
                    PreferFeedContent = request.PreferFeedContent,
                    FallbackToUrlIfContentMissing = request.FallbackToUrlIfContentMissing,
                    BackfillCutoffUtc = Backfill.Cutoff(now, request.BackfillValue, request.BackfillUnit),
                    CreatedUtc = now,
                    NextPollUtc = now.AddMinutes(request.PollIntervalMinutes), // not due while we read it below
                };
                db.FeedSubscriptions.Add(saved);
                await db.SaveChangesAsync(ct);
            }
        }

        await PollNewFeedAsync(saved, poller, db, now, ct);
        var created = (await LoadSummariesAsync(db, tracker, clock, user.Id, saved.Id, ct)).Single();
        return TypedResults.Created($"/api/feeds/{saved.Id}", created);
    }

    /// <summary>
    /// Reads a newly added feed straight away so its articles can be listed at once; nothing is sent to Instapaper here.
    /// When the read worked, the feed is made due again so the next tick pushes the new articles, as before.
    /// When it failed, the poller has already recorded the error and the feed waits a full interval.
    /// </summary>
    private static async Task PollNewFeedAsync(FeedSubscription feed, FeedPoller poller, AppDbContext db, DateTime now, CancellationToken ct)
    {
        await poller.PollAsync(feed.Id, ct);
        if (feed.ConsecutiveFailureCount == 0)
        {
            feed.NextPollUtc = now;
            await db.SaveChangesAsync(ct);
        }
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

    private static async Task<IResult> GetAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, FeedSyncTracker tracker, TimeProvider clock,
        HttpContext httpContext, CancellationToken ct)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        var summaries = await LoadSummariesAsync(db, tracker, clock, userId, id, ct);
        return summaries.Count == 0 ? TypedResults.NotFound() : TypedResults.Ok(summaries[0]);
    }

    /// <summary>Edits title, poll interval and content options. Only articles ingested from now on use the new content options.</summary>
    private static async Task<IResult> UpdateAsync(
        Guid id, UpdateFeedRequest request, UserManager<ApplicationUser> userManager, AppDbContext db,
        IFeedLimitsService feedLimits, FeedSyncTracker tracker, TimeProvider clock, HttpContext httpContext, CancellationToken ct)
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

        var limits = (await feedLimits.GetLimitsAsync(userId, ct)).Normalize();
        var errors = new Dictionary<string, string[]>();
        var title = request.Title?.Trim() ?? string.Empty;
        if (title.Length == 0) errors["title"] = ["Title is required."];
        else if (title.Length > CreateFeedRequest.MaxTitleLength) errors["title"] = [$"Title must be at most {CreateFeedRequest.MaxTitleLength} characters."];
        if (request.PollIntervalMinutes < limits.MinPollIntervalMinutes || request.PollIntervalMinutes > limits.MaxPollIntervalMinutes)
        {
            errors["pollIntervalMinutes"] =
                [$"Poll interval must be between {limits.MinPollIntervalMinutes} and {limits.MaxPollIntervalMinutes} minutes."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        feed.Title = title;
        feed.PollIntervalMinutes = request.PollIntervalMinutes;
        feed.PreferFeedContent = request.PreferFeedContent;
        feed.FallbackToUrlIfContentMissing = request.FallbackToUrlIfContentMissing;
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok((await LoadSummariesAsync(db, tracker, clock, userId, id, ct)).Single());
    }

    /// <summary>
    /// Pushes one article to Instapaper right now, whatever its status. Always 200 once a push was attempted (the body
    /// reports the outcome); 409 when the user has no usable Instapaper connection; 404 for another user's article.
    /// </summary>
    private static async Task<IResult> SyncArticleAsync(
        Guid id, Guid articleId, UserManager<ApplicationUser> userManager, AppDbContext db, ArticlePusher pusher,
        HttpContext httpContext, CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var article = await db.FeedArticles.Include(a => a.FeedSubscription).SingleOrDefaultAsync(
            a => a.Id == articleId && a.FeedSubscriptionId == id && a.FeedSubscription.UserId == user.Id, ct);
        if (article is null)
        {
            return TypedResults.NotFound(); // also what another user's article looks like
        }

        if (user.EncryptedInstapaperAccessToken is null)
        {
            return Conflict("Connect your Instapaper account in Settings before syncing articles.");
        }
        if (user.InstapaperBlockedReason is { } blocked)
        {
            return Conflict($"Pushes to Instapaper are paused ({blocked}). Reconnect or resume in Settings.");
        }
        if (!await pusher.PushNowAsync(article, user, ct))
        {
            return Conflict(user.InstapaperBlockedReason ?? "The stored Instapaper token could not be read. Reconnect Instapaper.");
        }

        await FeedHealth.RefreshAsync(db, id, ct); // the outcome may change the feed's health
        return TypedResults.Ok(new ArticleSyncResponse(
            article.Status.ToString(),
            article.Status == SyncStatus.Pushed ? article.PushedUtc : null,
            article.LastErrorMessage));
    }

    private static IResult Conflict(string message) =>
        TypedResults.Json(new { error = message }, statusCode: StatusCodes.Status409Conflict);

    private static FeedArticleDto ToArticleDto(FeedArticle a) => new()
    {
        Id = a.Id,
        Title = a.Title,
        Authors = a.Authors,
        ImageUrl = a.ImageUrl,
        Categories = a.Categories,
        ArticleUrl = a.ArticleUrl,
        PublishedUtc = a.PublishedUtc,
        Status = a.Status.ToString(),
        DeliveryType = a.DeliveryType.ToString(),
        RetryCount = a.RetryCount,
        NextRetryUtc = a.NextRetryUtc,
        LastErrorMessage = a.LastErrorMessage,
    };

    /// <summary>Soft-deletes the feed: hidden and no longer polled. Its article history is kept for a later re-add.</summary>
    private static async Task<IResult> DeleteAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, TimeProvider clock,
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

        feed.DeletedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    public const int MaxArticlePageSize = 100;

    /// <summary>One page of the feed's articles, newest first. 404 for another user's feed.</summary>
    private static async Task<IResult> ArticlesAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, HttpContext httpContext, CancellationToken ct,
        int page = 1, int pageSize = 20, string? statusFilter = null)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        if (page < 1) errors["page"] = ["Page must be at least 1."];
        if (pageSize is < 1 or > MaxArticlePageSize) errors["pageSize"] = [$"Page size must be between 1 and {MaxArticlePageSize}."];

        SyncStatus? status = null;
        if (!string.IsNullOrWhiteSpace(statusFilter) && !statusFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var name = statusFilter.Equals("Skipped", StringComparison.OrdinalIgnoreCase) ? nameof(SyncStatus.SkippedBacklog) : statusFilter;
            if (Enum.TryParse<SyncStatus>(name, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) status = parsed;
            else errors["statusFilter"] = ["Use All, Pending, Pushed, Failed or Skipped."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (!await db.FeedSubscriptions.AnyAsync(f => f.Id == id && f.UserId == userId, ct))
        {
            return TypedResults.NotFound(); // also what another user's feed looks like
        }

        var query = db.FeedArticles.AsNoTracking()
            .Where(a => a.FeedSubscriptionId == id && (status == null || a.Status == status));
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(a => a.PublishedUtc).ThenBy(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        var items = rows.Select(ToArticleDto).ToList();
        return TypedResults.Ok(new FeedArticlePage(items, total, page, pageSize));
    }

    /// <summary>Schedules the feed to sync at the next tick. A no-op while it is already syncing or already scheduled.</summary>
    private static async Task<IResult> SyncAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, IFeedLimitsService feedLimits,
        FeedSyncTracker tracker, TimeProvider clock, HttpContext httpContext, CancellationToken ct)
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

        if (feed.IsPaused)
        {
            return Conflict("Resume this feed before syncing it.");
        }

        var limits = (await feedLimits.GetLimitsAsync(userId, ct)).Normalize();
        if (!limits.AllowManualSync)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                type: FeedLimitContract.ManualSyncDisabledProblemType,
                title: "Manual sync is not available",
                detail: "Manual feed refreshes are disabled for your account.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (!tracker.IsSyncing(id) && feed.NextPollUtc > now)
        {
            if (limits.ManualSyncCooldown is { } cooldown && feed.LastPolledUtc is { } lastPolled)
            {
                var availableAt = lastPolled + cooldown;
                if (availableAt > now)
                {
                    var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((availableAt - now).TotalSeconds));
                    httpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                    return TypedResults.Problem(
                        statusCode: StatusCodes.Status429TooManyRequests,
                        type: FeedLimitContract.ManualSyncCooldownProblemType,
                        title: "Manual sync cooldown active",
                        detail: "This feed was polled recently. Wait before syncing it again.");
                }
            }

            feed.NextPollUtc = now;
            await db.SaveChangesAsync(ct);
        }

        var summary = (await LoadSummariesAsync(db, tracker, clock, userId, id, ct)).Single();
        return TypedResults.Accepted($"/api/feeds/{id}", summary);
    }

    /// <summary>Pauses scheduled polling and background pushes for the feed. Idempotent.</summary>
    private static async Task<IResult> PauseAsync(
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
            return TypedResults.NotFound();
        }

        if (!feed.IsPaused)
        {
            feed.IsPaused = true;
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok((await LoadSummariesAsync(db, tracker, clock, userId, id, ct)).Single());
    }

    /// <summary>Resumes a paused feed, enforcing <c>MaxActiveFeeds</c> atomically when paused.</summary>
    private static async Task<IResult> ResumeAsync(
        Guid id, UserManager<ApplicationUser> userManager, AppDbContext db, IFeedLimitsService feedLimits,
        FeedActivationLock activationLock, FeedSyncTracker tracker, TimeProvider clock, HttpContext httpContext,
        CancellationToken ct)
    {
        if (!Guid.TryParse(userManager.GetUserId(httpContext.User), out var userId))
        {
            return TypedResults.Unauthorized();
        }

        using (await activationLock.AcquireAsync(userId, ct))
        {
            var feed = await db.FeedSubscriptions.SingleOrDefaultAsync(f => f.Id == id && f.UserId == userId, ct);
            if (feed is null)
            {
                return TypedResults.NotFound();
            }

            if (feed.IsPaused)
            {
                var limits = (await feedLimits.GetLimitsAsync(userId, ct)).Normalize();
                if (limits.MaxActiveFeeds is { } maxActive && await CountActiveFeedsAsync(db, userId, ct) >= maxActive)
                {
                    return FeedLimitReached(maxActive);
                }

                feed.IsPaused = false;
                await db.SaveChangesAsync(ct);
            }
        }

        return TypedResults.Ok((await LoadSummariesAsync(db, tracker, clock, userId, id, ct)).Single());
    }

    private static Task<int> CountActiveFeedsAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        db.FeedSubscriptions.CountAsync(f => f.UserId == userId && !f.IsPaused, ct);

    private static IResult FeedLimitReached(int maxActiveFeeds) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            type: FeedLimitContract.FeedLimitProblemType,
            title: "Active feed limit reached",
            detail: $"You can have at most {maxActiveFeeds} active {(maxActiveFeeds == 1 ? "feed" : "feeds")} at a time. Pause or delete an existing feed first.");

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
        feed.IsPaused ? FeedSyncState.Idle
        : tracker.IsSyncing(feed.Id) ? FeedSyncState.Syncing
        : feed.NextPollUtc <= now ? FeedSyncState.Scheduled
        : FeedSyncState.Idle;

    private static FeedSummaryDto ToDto(FeedSubscription f, int total, int pushed, int failed, FeedSyncState syncState) => new()
    {
        Id = f.Id,
        Title = f.Title,
        FeedUrl = f.FeedUrl,
        ImageUrl = f.ImageUrl,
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
        IsPaused = f.IsPaused,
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
