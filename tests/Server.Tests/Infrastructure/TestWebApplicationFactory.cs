using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using RssToInstapaper.Server.Feeds;
using Microsoft.Extensions.Hosting;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Tests.Infrastructure;

/// <summary>
/// Hosts the real server with its data directory (DataProtection keys) redirected to a throwaway temp folder
/// and the database swapped for in-memory SQLite. Startup still applies the real migrations to it.
/// </summary>
public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new(SqliteTestDatabase.ConnectionString);
    private readonly Action<IServiceCollection>? _configureServices;

    public TestWebApplicationFactory() : this(null) { }

    internal TestWebApplicationFactory(Action<IServiceCollection>? configureServices) =>
        _configureServices = configureServices;

    public string DataDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Stands in for Instapaper's token endpoint, so no test ever touches the network.</summary>
    public IInstapaperOAuthClient OAuthClient { get; } = Substitute.For<IInstapaperOAuthClient>();

    /// <summary>Stands in for Instapaper's bookmark endpoint.</summary>
    public IInstapaperBookmarkClient BookmarkClient { get; } = Substitute.For<IInstapaperBookmarkClient>();

    /// <summary>Stands in for looking up favicons.</summary>
    public IFaviconService Favicons { get; } = Substitute.For<IFaviconService>();

    /// <summary>Stands in for fetching feeds, so no test touches the network.</summary>
    public IFeedFetcher FeedFetcher { get; } = CreateFeedFetcher();

    /// <summary>Adding a feed reads it at once, so by default every feed is an empty one; tests override this.</summary>
    private static IFeedFetcher CreateFeedFetcher()
    {
        var fetcher = Substitute.For<IFeedFetcher>();
        fetcher.FetchAsync(default!, default).ReturnsForAnyArgs(new ParsedFeed("Feed", []));
        return fetcher;
    }

    /// <summary>Stands in for Instapaper's <c>/api/2/me</c>; by default every token is valid.</summary>
    public IInstapaperAccountClient AccountClient { get; } = CreateAccountClient();

    private static IInstapaperAccountClient CreateAccountClient()
    {
        var client = Substitute.For<IInstapaperAccountClient>();
        client.GetCurrentUserAsync(default!, default).ReturnsForAnyArgs(
            new InstapaperAccountResult(TokenCheckOutcome.Valid, 17596597, "reader@example.com", false));
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Storage:DataDirectory", DataDirectory);

        builder.ConfigureTestServices(services =>
        {
            // Drop the file-backed registration (EF Core 9+ accumulates option configurations, so remove both).
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();

            services.RemoveAll<IInstapaperOAuthClient>();
            services.AddSingleton(OAuthClient);
            // Tests drive ticks by hand; a live timer would race with them.
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IInstapaperBookmarkClient>();
            services.AddSingleton(BookmarkClient);
            services.RemoveAll<IFaviconService>();
            services.AddSingleton(Favicons);
            services.RemoveAll<IFeedFetcher>();
            services.AddSingleton(FeedFetcher);
            services.RemoveAll<IInstapaperAccountClient>();
            services.AddSingleton(AccountClient);

            _connection.Open();
            services.AddDbContext<AppDbContext>(options => options.UseAppSqlite(_connection));
            _configureServices?.Invoke(services);
        });
    }

    /// <summary>
    /// Marks the instance as provisioned directly in the database, skipping the wizard, so tests can reach
    /// routes that return 428 before first-run setup. Idempotent.
    /// </summary>
    public async Task ProvisionAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.AppSettings.AnyAsync())
        {
            db.AppSettings.Add(new AppSettings { IsProvisioned = true });
            await db.SaveChangesAsync();
        }
    }

    public const string DefaultPassword = "Correct-Horse-9";

    /// <summary>Creates a user through Identity (real password hashing and lockout settings).</summary>
    public async Task<ApplicationUser> CreateUserAsync(
        string username, UserRole role = UserRole.User, string password = DefaultPassword, Action<ApplicationUser>? configure = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = username, Role = role };
        configure?.Invoke(user);
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
        }
        return user;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
    }
}
