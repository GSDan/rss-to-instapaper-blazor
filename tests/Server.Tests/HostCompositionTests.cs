using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests;

/// <summary>Verifies Server.Core host composition, TryAdd override precedence, and non-/api/* webhook boundary (specs/07-extensibility.md §2).</summary>
public sealed class HostCompositionTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new(SqliteTestDatabase.ConnectionString);
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));
    private WebApplication _app = null!;

    private sealed class CustomFeedLimitsService : IFeedLimitsService
    {
        public static readonly UserFeedLimits Limits = new(MaxActiveFeeds: 4, MinPollIntervalMinutes: 120, MaxPollIntervalMinutes: 1440, AllowManualSync: false, ManualSyncCooldown: null);
        public Task<UserFeedLimits> GetLimitsAsync(Guid userId, CancellationToken ct) => Task.FromResult(Limits);
    }

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:DataDirectory"] = _dataDir,
        });

        // Register a custom policy BEFORE AddRssToInstapaperCore to prove TryAdd* preserves host overrides.
        builder.Services.AddScoped<IFeedLimitsService, CustomFeedLimitsService>();
        builder.Services.AddRssToInstapaperCore(builder.Configuration, builder.Environment, options =>
        {
            options.ConfigureAuth = auth =>
            {
                auth.AllowEmailLogin = true;
                auth.RequireUniqueEmail = true;
            };
            options.ConfigureIdentity = identity => identity.AddDefaultTokenProviders();
        });

        builder.Services.RemoveAll<IHostedService>();
        builder.Services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
        builder.Services.RemoveAll<DbContextOptions<AppDbContext>>();
        _connection.Open();
        builder.Services.AddDbContext<AppDbContext>(options => options.UseAppSqlite(_connection));

        _app = builder.Build();
        await _app.Services.MigrateDatabaseAsync();

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AppSettings.Add(new AppSettings { IsProvisioned = true });
            await db.SaveChangesAsync();
        }

        _app.UseRssToInstapaperCoreMiddleware();
        _app.MapRssToInstapaperCoreEndpoints(mapStaticAssets: false);

        // External machine-to-machine callback mounted outside /api/* (specs/07-extensibility.md §2.2).
        _app.MapPost("/webhooks/test", () => Results.Ok(new { received = true })).AllowAnonymous();

        _app.MapRssToInstapaperFallback();
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_dataDir))
        {
            Directory.Delete(_dataDir, recursive: true);
        }
    }

    [Fact]
    public async Task HostRegisteredLimitsService_OverridesCoreDefault()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IFeedLimitsService>();

        service.Should().BeOfType<CustomFeedLimitsService>();
        (await service.GetLimitsAsync(Guid.NewGuid(), default)).Should().Be(CustomFeedLimitsService.Limits);
    }

    [Fact]
    public async Task NonApiPostEndpoint_BypassesAntiforgery_WhileApiPostRemainsProtected()
    {
        var client = _app.GetTestClient();

        var webhook = await client.PostAsJsonAsync("/webhooks/test", new { ping = 1 });
        webhook.StatusCode.Should().Be(HttpStatusCode.OK);

        var apiWithoutToken = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Username = "u", Password = "p" });
        apiWithoutToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await apiWithoutToken.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Type.Should().Be(AntiforgeryContract.ProblemType);
    }

    [Fact]
    public async Task ConfigureIdentity_IsInvokedDuringCoreRegistration_AndAllowsTokenProviders()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = "reset@example.com", Email = "reset@example.com" };
        (await users.CreateAsync(user, "Correct-Horse-9")).Succeeded.Should().BeTrue();

        var token = await users.GeneratePasswordResetTokenAsync(user);

        token.Should().NotBeNullOrWhiteSpace();
    }
}
