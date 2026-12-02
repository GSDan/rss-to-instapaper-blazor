using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Identity;

/// <summary><c>/api/auth/*</c> (specs/03-api-contracts.md §1). Fresh provisioned host per test.</summary>
public sealed class AuthEndpointsTests : IAsyncLifetime, IDisposable
{
    private readonly TestWebApplicationFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _factory.ProvisionAsync();
        _client = _factory.CreateBrowserClient();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Login_ValidCredentials_SignsInAndMeDescribesTheUser()
    {
        var user = await _factory.CreateUserAsync("dan", UserRole.Admin);

        (await LoginAsync("dan")).StatusCode.Should().Be(HttpStatusCode.OK);

        var me = await _client.GetFromJsonAsync<MeResponse>("/api/auth/me");
        me.Should().BeEquivalentTo(new MeResponse
        {
            UserId = user.Id,
            Username = "dan",
            Role = "Admin",
            HasInstapaperCredentials = false,
            InstapaperUsername = null,
            InstapaperBlockedReason = null,
            InstapaperOAuthAvailable = false,
        });
    }

    [Fact]
    public async Task Login_IssuesPersistentHttpOnlyLaxCookie()
    {
        await _factory.CreateUserAsync("dan");

        var response = await LoginAsync("dan");

        var cookie = response.Headers.GetValues("Set-Cookie")
            .Should().ContainSingle(c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal)).Subject;
        cookie.Should().ContainEquivalentOf("httponly").And.ContainEquivalentOf("samesite=lax").And.ContainEquivalentOf("expires=");
    }

    [Fact]
    public async Task Login_UsernameIsTrimmed()
    {
        await _factory.CreateUserAsync("dan");

        (await LoginAsync("  dan ")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownUser_AreIndistinguishable()
    {
        await _factory.CreateUserAsync("dan");

        var wrongPassword = await LoginAsync("dan", "Wrong-Password-1");
        var unknownUser = await LoginAsync("nobody");

        wrongPassword.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unknownUser.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var a = await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>();
        var b = await unknownUser.Content.ReadFromJsonAsync<ProblemDetails>();
        (a!.Title, a.Detail).Should().Be((b!.Title, b.Detail));
    }

    [Fact]
    public async Task Login_MissingFields_Returns400WithFieldErrors()
    {
        var response = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Username = " " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        problem!.Errors.Keys.Should().BeEquivalentTo("username", "password");
    }

    [Fact]
    public async Task Login_RepeatedFailures_LockTheAccount_EvenForTheRightPassword()
    {
        await _factory.CreateUserAsync("dan");
        for (var i = 0; i < 5; i++)
        {
            (await LoginAsync("dan", "Wrong-Password-1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var correct = await LoginAsync("dan");

        correct.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await users.IsLockedOutAsync((await users.FindByNameAsync("dan"))!)).Should().BeTrue();
    }

    [Fact]
    public async Task Login_SuccessResetsTheFailureCount()
    {
        await _factory.CreateUserAsync("dan");
        for (var i = 0; i < 4; i++) await LoginAsync("dan", "Wrong-Password-1");
        (await LoginAsync("dan")).StatusCode.Should().Be(HttpStatusCode.OK);

        for (var i = 0; i < 4; i++) await LoginAsync("dan", "Wrong-Password-1");

        (await LoginAsync("dan")).StatusCode.Should().Be(HttpStatusCode.OK, "four failures after a success must not lock");
    }

    [Fact]
    public async Task Login_IssuesTokenForTheSignedInUser_SoTheNextMutationWorks()
    {
        await _factory.CreateUserAsync("dan");
        await LoginAsync("dan");

        // The browser client sends whatever XSRF-TOKEN it holds; it only works if login rotated it.
        (await _client.PostAsync("/api/auth/logout", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_EndsTheSession_AndIssuesAnAnonymousToken()
    {
        await _factory.CreateUserAsync("dan");
        await LoginAsync("dan");

        (await _client.PostAsync("/api/auth/logout", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _client.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // Logging straight back in works without a refreshing GET: logout handed out an anonymous token.
        (await LoginAsync("dan")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_Anonymous_Returns401()
    {
        (await _client.PostAsync("/api/auth/logout", content: null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Me_Anonymous_Returns401()
    {
        (await _client.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Me_ReportsInstapaperConnectionState()
    {
        await _factory.CreateUserAsync("dan", configure: u =>
        {
            u.EncryptedInstapaperAccessToken = "ciphertext";
            u.InstapaperUsername = "reader@example.com";
            u.InstapaperBlockedReason = "HTTP 401: Invalid token";
        });
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settings = db.AppSettings.Single();
            settings.InstapaperClientId = "client";
            settings.EncryptedInstapaperClientSecret = "ciphertext";
            settings.PublicBaseUrl = "https://rss.example.com";
            await db.SaveChangesAsync();
        }
        await LoginAsync("dan");

        var me = await _client.GetFromJsonAsync<MeResponse>("/api/auth/me");

        me!.Role.Should().Be("User");
        me.HasInstapaperCredentials.Should().BeTrue();
        me.InstapaperUsername.Should().Be("reader@example.com");
        me.InstapaperBlockedReason.Should().Be("HTTP 401: Invalid token");
        me.InstapaperOAuthAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task Me_DeletedUser_Returns401()
    {
        var user = await _factory.CreateUserAsync("dan");
        await LoginAsync("dan");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.DeleteAsync((await users.FindByIdAsync(user.Id.ToString()))!);
        }

        (await _client.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Authorization_IsDenyByDefault()
    {
        var policies = _factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        var fallback = await policies.GetFallbackPolicyAsync();

        fallback.Should().NotBeNull("endpoints without explicit metadata must require a signed-in user");
        fallback!.Requirements.Should().ContainSingle(r => r is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task AdminPolicy_RequiresTheAdminRole()
    {
        var policy = await _factory.Services.GetRequiredService<IAuthorizationPolicyProvider>()
            .GetPolicyAsync(AuthorizationPolicies.Admin);

        policy!.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement>()
            .Should().ContainSingle().Which.AllowedRoles.Should().Equal("Admin");
    }

    private Task<HttpResponseMessage> LoginAsync(string username, string password = TestWebApplicationFactory.DefaultPassword) =>
        _client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Username = username, Password = password });

    public void Dispose()
    {
        _client?.Dispose();
        _factory.Dispose();
    }
}
