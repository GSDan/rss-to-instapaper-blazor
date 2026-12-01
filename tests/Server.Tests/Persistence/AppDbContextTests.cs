using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Tests.Infrastructure;

namespace RssToInstapaper.Server.Tests.Persistence;

public sealed class AppDbContextTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    [Fact]
    public void Migrations_CoverTheCurrentModel()
    {
        using var db = _database.CreateContext();

        db.Database.GetPendingMigrations().Should().BeEmpty();
        db.Database.HasPendingModelChanges().Should().BeFalse("run `dotnet ef migrations add` after changing the model");
    }

    [Fact]
    public async Task Enums_AreStoredAsStrings()
    {
        var (user, feed) = await SeedUserAndFeedAsync(UserRole.Admin);
        await SeedArticleAsync(feed.Id, "hash", a => { a.Status = SyncStatus.SkippedBacklog; a.DeliveryType = DeliveryMethod.UrlScrapeFallback; });

        ScalarSql($"SELECT Role FROM AspNetUsers WHERE Id = '{user.Id.ToString().ToUpperInvariant()}'").Should().Be("Admin");
        ScalarSql("SELECT HealthStatus FROM FeedSubscriptions").Should().Be("Healthy");
        ScalarSql("SELECT Status FROM FeedArticles").Should().Be("SkippedBacklog");
        ScalarSql("SELECT DeliveryType FROM FeedArticles").Should().Be("UrlScrapeFallback");
    }

    [Fact]
    public async Task DateTimes_AreReadBackAsUtc()
    {
        var (_, feed) = await SeedUserAndFeedAsync();
        var published = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var article = await SeedArticleAsync(feed.Id, "hash", a => { a.PublishedUtc = published; a.NextRetryUtc = published; });

        await using var db = _database.CreateContext();
        var loaded = await db.FeedArticles.SingleAsync(a => a.Id == article.Id);

        loaded.PublishedUtc.Should().Be(published);
        loaded.PublishedUtc.Kind.Should().Be(DateTimeKind.Utc);
        loaded.NextRetryUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task DateTimes_LocalValuesAreConvertedToUtcOnWrite()
    {
        var (_, feed) = await SeedUserAndFeedAsync();
        var utc = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        var article = await SeedArticleAsync(feed.Id, "hash", a => a.PublishedUtc = utc.ToLocalTime());

        await using var db = _database.CreateContext();
        (await db.FeedArticles.SingleAsync(a => a.Id == article.Id)).PublishedUtc.Should().Be(utc);
    }

    [Fact]
    public async Task ArticleDeduplicationHash_IsUniquePerFeed()
    {
        var (_, feed) = await SeedUserAndFeedAsync();
        await SeedArticleAsync(feed.Id, "same-hash");

        var duplicate = () => SeedArticleAsync(feed.Id, "same-hash");

        await duplicate.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task ArticleDeduplicationHash_MayRepeatAcrossFeeds()
    {
        var (_, feedA) = await SeedUserAndFeedAsync();
        var (_, feedB) = await SeedUserAndFeedAsync();
        await SeedArticleAsync(feedA.Id, "same-hash");

        var sameHashOtherFeed = () => SeedArticleAsync(feedB.Id, "same-hash");

        await sameHashOtherFeed.Should().NotThrowAsync();
    }

    [Fact]
    public async Task InviteTokenHash_IsUnique()
    {
        var (user, _) = await SeedUserAndFeedAsync();
        await SeedInviteAsync(user.Id, "token-hash");

        var duplicate = () => SeedInviteAsync(user.Id, "token-hash");

        await duplicate.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task DeletingUser_CascadesToFeedsAndArticles()
    {
        var (user, feed) = await SeedUserAndFeedAsync();
        await SeedArticleAsync(feed.Id, "hash");

        // ExecuteDelete bypasses the change tracker, so this exercises the database's own FK rules.
        await using var db = _database.CreateContext();
        await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();

        (await db.FeedSubscriptions.CountAsync()).Should().Be(0);
        (await db.FeedArticles.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task DeletingUser_WhoCreatedInvites_IsRestricted()
    {
        var (user, _) = await SeedUserAndFeedAsync();
        await SeedInviteAsync(user.Id, "token-hash");

        await using var db = _database.CreateContext();
        var delete = () => db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();

        await delete.Should().ThrowAsync<SqliteException>().Where(e => e.SqliteErrorCode == 19); // SQLITE_CONSTRAINT
    }

    [Fact]
    public async Task AppSettings_UsesTheSingletonIdAsIs()
    {
        await using (var db = _database.CreateContext())
        {
            db.AppSettings.Add(new AppSettings { IsProvisioned = true });
            await db.SaveChangesAsync();
        }

        await using var verify = _database.CreateContext();
        (await verify.AppSettings.SingleAsync()).Id.Should().Be(AppSettings.SingletonId);
    }

    [Fact]
    public async Task FileDatabase_OpensWithWalAndBusyTimeout()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            builder.UseAppSqlite($"Data Source={Path.Combine(directory, "app.db")};Pooling=False");

            await using var db = new AppDbContext(builder.Options);
            await db.Database.OpenConnectionAsync();
            var connection = db.Database.GetDbConnection();

            Pragma(connection, "journal_mode").Should().Be("wal");
            Pragma(connection, "busy_timeout").Should().Be(5000L);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static object? Pragma(System.Data.Common.DbConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {name};";
        return command.ExecuteScalar();
    }

    private object? ScalarSql(string sql)
    {
        using var command = _database.Connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private async Task<(ApplicationUser User, FeedSubscription Feed)> SeedUserAndFeedAsync(UserRole role = UserRole.User)
    {
        var name = "user-" + Guid.NewGuid().ToString("N");
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = name, NormalizedUserName = name.ToUpperInvariant(), Role = role };
        var feed = new FeedSubscription { User = user, Title = "Feed", FeedUrl = "https://example.com/rss?token=secret" };

        await using var db = _database.CreateContext();
        db.AddRange(user, feed);
        await db.SaveChangesAsync();
        return (user, feed);
    }

    private async Task<FeedArticle> SeedArticleAsync(Guid feedId, string hash, Action<FeedArticle>? configure = null)
    {
        var article = new FeedArticle
        {
            FeedSubscriptionId = feedId,
            ArticleDeduplicationHash = hash,
            ArticleUrl = "https://example.com/a",
            Title = "Article",
            PublishedUtc = DateTime.UtcNow,
        };
        configure?.Invoke(article);

        await using var db = _database.CreateContext();
        db.FeedArticles.Add(article);
        await db.SaveChangesAsync();
        return article;
    }

    private async Task SeedInviteAsync(Guid createdBy, string tokenHash)
    {
        await using var db = _database.CreateContext();
        db.InviteTokens.Add(new InviteToken { CreatedByUserId = createdBy, TokenHash = tokenHash, ExpiresUtc = DateTime.UtcNow.AddDays(7) });
        await db.SaveChangesAsync();
    }

    public void Dispose() => _database.Dispose();
}
