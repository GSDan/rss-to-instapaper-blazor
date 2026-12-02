using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Provisioning;

/// <summary>
/// First-run provisioning over HTTP (specs/01-architecture-srs.md §2, specs/05-testing-strategy.md Module G).
/// xUnit creates a new instance per test, so each test gets its own unprovisioned host and database.
/// </summary>
public sealed class BootstrapEndpointsTests : IDisposable
{
    private const string WhoAmIPath = "/test/whoami";

    private static readonly BootstrapRequest ValidRequest = new()
    {
        AdminUsername = "admin",
        AdminPassword = "SuperSecretPassword123!",
    };

    private readonly TestWebApplicationFactory _factory = new();
    private readonly WebApplicationFactoryClient _app;

    public BootstrapEndpointsTests()
    {
        // A test-only endpoint reporting who the Identity cookie authenticates as (no /api/auth/me yet).
        var factory = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, WhoAmIStartupFilter>()));
        _app = new WebApplicationFactoryClient(factory.CreateBrowserClient(), factory.Services);
    }

    [Fact]
    public async Task Status_Unprovisioned_ReturnsFalse()
    {
        var status = await _app.Client.GetFromJsonAsync<BootstrapStatusResponse>("/api/bootstrap/status");

        status!.IsProvisioned.Should().BeFalse();
    }

    [Theory]
    [InlineData("/api/feeds")]
    [InlineData("/api/auth/me")]
    [InlineData("/api/does-not-exist")]
    public async Task Unprovisioned_ApiRoutesReturn428_ExceptBootstrapAndHealthz(string apiPath)
    {
        var gated = await _app.Client.GetAsync(apiPath);
        gated.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
        gated.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        (await _app.Client.GetAsync("/healthz")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _app.Client.GetAsync("/api/bootstrap/status")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/setup")]
    public async Task Unprovisioned_SpaRoutesStillServe_SoTheWizardCanLoad(string path)
    {
        var response = await _app.Client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
    }

    [Fact]
    public async Task Bootstrap_ValidRequest_SeedsAdminAndSettings()
    {
        var request = ValidRequest with
        {
            InstapaperClientId = " client_xyz ",
            InstapaperClientSecret = "secret_abc",
            PublicBaseUrl = "https://rss.example.com/",
        };

        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var admin = await db.Users.SingleAsync();
        admin.UserName.Should().Be("admin");
        admin.Role.Should().Be(UserRole.Admin);
        admin.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain(request.AdminPassword);

        var settings = await db.AppSettings.SingleAsync();
        settings.IsProvisioned.Should().BeTrue();
        settings.InstapaperClientId.Should().Be("client_xyz");
        settings.PublicBaseUrl.Should().Be("https://rss.example.com");
        settings.EncryptedInstapaperClientSecret.Should().NotBeNullOrEmpty().And.NotContain("secret_abc");
        scope.ServiceProvider.GetRequiredService<ITokenEncryptionService>()
            .Unprotect(settings.EncryptedInstapaperClientSecret!).Should().Be("secret_abc");
    }

    [Fact]
    public async Task Bootstrap_WithoutOptionalFields_LeavesInstapaperSettingsEmpty()
    {
        (await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest)).StatusCode.Should().Be(HttpStatusCode.OK);

        await using var scope = _app.Services.CreateAsyncScope();
        var settings = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.SingleAsync();

        settings.InstapaperClientId.Should().BeNull();
        settings.EncryptedInstapaperClientSecret.Should().BeNull();
        settings.PublicBaseUrl.Should().BeNull();
    }

    [Fact]
    public async Task Bootstrap_ValidRequest_SignsInAdminWithRoleClaim()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest);

        var authCookie = response.Headers.GetValues("Set-Cookie")
            .Should().ContainSingle(c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal)).Subject;
        authCookie.Should().ContainEquivalentOf("httponly").And.ContainEquivalentOf("samesite=lax");

        // The client keeps the cookie, so the next request is authenticated as the new admin.
        var whoAmI = await _app.Client.GetFromJsonAsync<Dictionary<string, string?>>(WhoAmIPath);
        whoAmI!["name"].Should().Be("admin");
        whoAmI["role"].Should().Be("Admin");
    }

    [Fact]
    public async Task Bootstrap_OpensTheProvisioningGate()
    {
        await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest);

        (await _app.Client.GetAsync("/api/does-not-exist")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _app.Client.GetFromJsonAsync<BootstrapStatusResponse>("/api/bootstrap/status"))!.IsProvisioned.Should().BeTrue();
    }

    [Fact]
    public async Task Bootstrap_SecondCall_Returns403()
    {
        (await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest)).StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest with { AdminUsername = "intruder" });

        second.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await using var scope = _app.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Bootstrap_MissingCredentials_Returns400WithFieldErrors()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", new BootstrapRequest { AdminUsername = "  " });

        var problem = await ReadValidationProblemAsync(response);
        problem.Errors.Keys.Should().BeEquivalentTo("adminUsername", "adminPassword");
        await AssertStillUnprovisionedAsync();
    }

    [Fact]
    public async Task Bootstrap_WeakPassword_Returns400AndCreatesNothing()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest with { AdminPassword = "short" });

        var problem = await ReadValidationProblemAsync(response);
        problem.Errors.Keys.Should().Equal("adminPassword");
        await AssertStillUnprovisionedAsync();
    }

    [Fact]
    public async Task Bootstrap_SeveralInvalidFields_ReportsAllErrorsInOneResponse()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap",
            ValidRequest with { AdminPassword = "short", PublicBaseUrl = "https://example.com/rss" });

        (await ReadValidationProblemAsync(response)).Errors.Keys.Should().BeEquivalentTo("adminPassword", "publicBaseUrl");
    }

    [Fact]
    public async Task Bootstrap_ClientIdWithoutSecret_Returns400()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest with { InstapaperClientId = "client_xyz" });

        (await ReadValidationProblemAsync(response)).Errors.Keys.Should().Equal("instapaperClientSecret");
        await AssertStillUnprovisionedAsync();
    }

    [Fact]
    public async Task Bootstrap_PublicBaseUrlWithPath_Returns400()
    {
        var response = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest with { PublicBaseUrl = "https://example.com/rss" });

        (await ReadValidationProblemAsync(response)).Errors.Keys.Should().Equal("publicBaseUrl");
        await AssertStillUnprovisionedAsync();
    }

    [Fact]
    public async Task Bootstrap_AfterFailedAttempt_CanStillSucceed()
    {
        await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest with { AdminPassword = "short" });

        var retry = await _app.Client.PostAsJsonAsync("/api/bootstrap", ValidRequest);

        retry.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpValidationProblemDetails> ReadValidationProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!;
    }

    private async Task AssertStillUnprovisionedAsync()
    {
        (await _app.Client.GetFromJsonAsync<BootstrapStatusResponse>("/api/bootstrap/status"))!.IsProvisioned.Should().BeFalse();

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Users.AnyAsync()).Should().BeFalse();
        (await db.AppSettings.AnyAsync()).Should().BeFalse();
    }

    public void Dispose()
    {
        _app.Client.Dispose();
        _factory.Dispose();
    }

    private sealed record WebApplicationFactoryClient(HttpClient Client, IServiceProvider Services);

    private sealed class WhoAmIStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map(WhoAmIPath, whoAmI => whoAmI.Run(async context =>
            {
                var result = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
                var user = result.Principal ?? new ClaimsPrincipal();
                await context.Response.WriteAsJsonAsync(new Dictionary<string, string?>
                {
                    ["name"] = user.Identity?.Name,
                    ["role"] = user.FindFirstValue(ClaimTypes.Role),
                });
            }));
            next(app);
        };
    }
}
