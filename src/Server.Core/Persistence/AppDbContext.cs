using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Persistence;

/// <summary>EF Core schema per specs/02-data-models.md ("EF Core Configuration").</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<InviteToken> InviteTokens => Set<InviteToken>();
    public DbSet<AppSettings> AppSettings => Set<AppSettings>();
    public DbSet<FeedSubscription> FeedSubscriptions => Set<FeedSubscription>();
    public DbSet<FeedArticle> FeedArticles => Set<FeedArticle>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All DateTime values are UTC; SQLite stores them as text without a kind, so restore it on read.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();

        // Enums are stored as strings.
        configurationBuilder.Properties<UserRole>().HaveConversion<string>();
        configurationBuilder.Properties<FeedHealthStatus>().HaveConversion<string>();
        configurationBuilder.Properties<SyncStatus>().HaveConversion<string>();
        configurationBuilder.Properties<DeliveryMethod>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(user =>
        {
            user.HasMany(u => u.Feeds)
                .WithOne(f => f.User)
                .HasForeignKey(f => f.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            user.HasMany(u => u.CreatedInvites)
                .WithOne(i => i.CreatedByUser)
                .HasForeignKey(i => i.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<InviteToken>(invite =>
        {
            invite.HasIndex(i => i.TokenHash).IsUnique();
        });

        builder.Entity<AppSettings>(settings =>
        {
            settings.Property(s => s.Id).ValueGeneratedNever();
        });

        builder.Entity<FeedSubscription>(feed =>
        {
            feed.HasIndex(f => f.NextPollUtc);
            feed.HasIndex(f => f.UserId);
            feed.HasQueryFilter(f => f.DeletedUtc == null);

            feed.HasMany(f => f.Articles)
                .WithOne(a => a.FeedSubscription)
                .HasForeignKey(a => a.FeedSubscriptionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<FeedArticle>(article =>
        {
            article.HasIndex(a => new { a.FeedSubscriptionId, a.ArticleDeduplicationHash }).IsUnique();
            article.HasIndex(a => new { a.Status, a.NextRetryUtc });
            article.HasQueryFilter(a => a.FeedSubscription.DeletedUtc == null);
        });
    }

    /// <summary>Writes UTC (converting local times) and reads back with <see cref="DateTimeKind.Utc"/>.</summary>
    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v,
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}
