using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Server.Users;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Users;

/// <summary>Invites, registration, password change and admin endpoints (specs/03-api-contracts.md §2).</summary>
public sealed class UserManagementTests : IAsyncLifetime, IDisposable
{
    private const string NewPassword = "Brand-New-Pass-7";

    private readonly TestWebApplicationFactory _factory = new();
    private HttpClient _admin = null!;

    public async Task InitializeAsync()
    {
        await _factory.ProvisionAsync();
        await _factory.CreateUserAsync("admin", UserRole.Admin);
        _admin = await SignedInClientAsync(_factory, "admin");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- Invites ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateInvite_AsAdmin_ReturnsOneTimeTokenAndStoresOnlyItsHash()
    {
        var before = DateTime.UtcNow;

        var response = await _admin.PostAsJsonAsync("/api/invites", new CreateInviteRequest { ExpiresInDays = 7 });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var invite = (await response.Content.ReadFromJsonAsync<CreateInviteResponse>())!;
        invite.InviteToken.Should().StartWith("inv_").And.HaveLength("inv_".Length + 43, "256 random bits, base64url");
        invite.InviteUrl.Should().Be("/register#token=" + invite.InviteToken, "the token travels in the fragment, never to server logs");
        invite.ExpiresUtc.Should().BeCloseTo(before.AddDays(7), TimeSpan.FromMinutes(1));

        await using var scope = _factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InviteTokens.SingleAsync();
        stored.TokenHash.Should().Be(InviteTokens.Hash(invite.InviteToken)).And.NotContain(invite.InviteToken);
        stored.ConsumedUtc.Should().BeNull();
    }

    [Fact]
    public async Task CreateInvite_TokensAreUnique()
    {
        var a = await CreateInviteAsync();
        var b = await CreateInviteAsync();

        a.Should().NotBe(b);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public async Task CreateInvite_ExpiryOutOfRange_Returns400(int days)
    {
        var response = await _admin.PostAsJsonAsync("/api/invites", new CreateInviteRequest { ExpiresInDays = days });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("expiresInDays");
    }

    // ---- Registration ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Register_ValidInvite_CreatesUserSignsInAndConsumesInvite()
    {
        var token = await CreateInviteAsync();
        var client = _factory.CreateBrowserClient();

        var response = await RegisterAsync(client, token, "newuser");

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/auth/me");
        me!.Username.Should().Be("newuser");
        me.Role.Should().Be("User", "invites never grant admin");

        await using var scope = _factory.Services.CreateAsyncScope();
        var invite = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InviteTokens.SingleAsync();
        invite.ConsumedUtc.Should().NotBeNull();
        invite.ConsumedByUserId.Should().Be(me.UserId);
    }

    [Fact]
    public async Task Register_RotatesAntiforgeryToken_SoTheNextMutationWorks()
    {
        var client = _factory.CreateBrowserClient();
        await RegisterAsync(client, await CreateInviteAsync(), "newuser");

        var change = await client.PutAsJsonAsync("/api/user/password",
            new ChangePasswordRequest { CurrentPassword = TestWebApplicationFactory.DefaultPassword, NewPassword = NewPassword });

        change.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RegisterWithToken_ExpiredOrConsumedToken_Returns400()
    {
        var consumed = await CreateInviteAsync();
        (await RegisterAsync(_factory.CreateBrowserClient(), consumed, "first")).StatusCode.Should().Be(HttpStatusCode.Created);

        var expired = await CreateInviteAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hash = InviteTokens.Hash(expired);
            await db.InviteTokens.Where(i => i.TokenHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        foreach (var (token, username) in new[] { (consumed, "second"), (expired, "third"), ("inv_made-up", "fourth") })
        {
            var response = await RegisterAsync(_factory.CreateBrowserClient(), token, username);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("inviteToken");
        }
        (await UserCountAsync()).Should().Be(2, "only the admin and the first registration exist");
    }

    [Fact]
    public async Task Register_ReportsAllFieldErrorsAtOnce()
    {
        var response = await RegisterAsync(_factory.CreateBrowserClient(), "inv_made-up", " ", password: "weak");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys
            .Should().BeEquivalentTo("inviteToken", "username", "password");
    }

    [Fact]
    public async Task Register_UsernameTaken_Returns400_AndLeavesTheInviteUsable()
    {
        var token = await CreateInviteAsync();

        var taken = await RegisterAsync(_factory.CreateBrowserClient(), token, "ADMIN"); // usernames are case-insensitive

        taken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await taken.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("username");
        (await RegisterAsync(_factory.CreateBrowserClient(), token, "someone-else")).StatusCode
            .Should().Be(HttpStatusCode.Created, "a failed registration must not burn the invite");
    }

    [Fact]
    public async Task Register_WeakPassword_Returns400_AndLeavesTheInviteUsable()
    {
        var token = await CreateInviteAsync();

        (await RegisterAsync(_factory.CreateBrowserClient(), token, "newuser", password: "weak")).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        (await RegisterAsync(_factory.CreateBrowserClient(), token, "newuser")).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ---- Password change -------------------------------------------------------------------------------------

    [Fact]
    public async Task ChangePassword_Valid_ChangesItAndKeepsThisSession()
    {
        var response = await _admin.PutAsJsonAsync("/api/user/password",
            new ChangePasswordRequest { CurrentPassword = TestWebApplicationFactory.DefaultPassword, NewPassword = NewPassword });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _admin.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoginAsync(_factory.CreateBrowserClient(), "admin")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginAsync(_factory.CreateBrowserClient(), "admin", NewPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangePassword_EndsTheUsersOtherSessions()
    {
        // Validate the security stamp on every request so the effect is visible immediately.
        var host = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero)));
        var laptop = await SignedInClientAsync(host, "admin");
        var phone = await SignedInClientAsync(host, "admin");

        (await laptop.PutAsJsonAsync("/api/user/password",
            new ChangePasswordRequest { CurrentPassword = TestWebApplicationFactory.DefaultPassword, NewPassword = NewPassword }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await laptop.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await phone.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_Returns400OnThatField()
    {
        var response = await _admin.PutAsJsonAsync("/api/user/password",
            new ChangePasswordRequest { CurrentPassword = "Not-The-Password-1", NewPassword = NewPassword });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("currentPassword");
    }

    [Fact]
    public async Task ChangePassword_WeakNewPassword_Returns400OnThatField()
    {
        var response = await _admin.PutAsJsonAsync("/api/user/password",
            new ChangePasswordRequest { CurrentPassword = TestWebApplicationFactory.DefaultPassword, NewPassword = "weak" });

        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("newPassword");
    }

    [Fact]
    public async Task ChangePassword_Anonymous_Returns401()
    {
        var response = await _factory.CreateBrowserClient().PutAsJsonAsync("/api/user/password", new ChangePasswordRequest());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- Admin -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AdminRoutes_NonAdmin_Returns403()
    {
        await _factory.CreateUserAsync("regular");
        var user = await SignedInClientAsync(_factory, "regular");

        (await user.GetAsync("/api/admin/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync("/api/admin/settings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PutAsJsonAsync("/api/admin/settings", new UpdateAdminSettingsRequest())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/invites", new CreateInviteRequest())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AdminRoutes_Anonymous_Returns401()
    {
        var anonymous = _factory.CreateBrowserClient();

        (await anonymous.GetAsync("/api/admin/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/invites", new CreateInviteRequest())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ListUsers_ReportsFeedCountsWithoutExposingFeeds()
    {
        var reader = await _factory.CreateUserAsync("reader", configure: u => u.EncryptedInstapaperAccessToken = "ciphertext");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.FeedSubscriptions.AddRange(
                new FeedSubscription { UserId = reader.Id, Title = "Secret Feed Title", FeedUrl = "https://example.com/rss?token=private-feed-token" },
                new FeedSubscription { UserId = reader.Id, Title = "Another", FeedUrl = "https://example.com/other" });
            await db.SaveChangesAsync();
        }

        var response = await _admin.GetAsync("/api/admin/users");
        var raw = await response.Content.ReadAsStringAsync();
        var users = (await response.Content.ReadFromJsonAsync<List<AdminUserResponse>>())!;

        raw.Should().NotContain("Secret Feed Title").And.NotContain("private-feed-token").And.NotContain("example.com");
        users.Select(u => u.Username).Should().Equal("admin", "reader");
        var readerRow = users.Single(u => u.Username == "reader");
        readerRow.Should().BeEquivalentTo(new { Role = "User", HasInstapaperCredentials = true, FeedCount = 2 });
        users.Single(u => u.Username == "admin").Should().BeEquivalentTo(new { Role = "Admin", HasInstapaperCredentials = false, FeedCount = 0 });
    }

    [Fact]
    public async Task Settings_RoundTrip_NeverReturnsTheSecret()
    {
        var put = await _admin.PutAsJsonAsync("/api/admin/settings", new UpdateAdminSettingsRequest
        {
            InstapaperClientId = " client_xyz ",
            InstapaperClientSecret = "secret_abc",
            PublicBaseUrl = "https://rss.example.com/",
        });

        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await (await _admin.GetAsync("/api/admin/settings")).Content.ReadAsStringAsync();
        raw.Should().NotContain("secret_abc");
        var settings = await _admin.GetFromJsonAsync<AdminSettingsResponse>("/api/admin/settings");
        settings.Should().BeEquivalentTo(new AdminSettingsResponse
        {
            InstapaperClientId = "client_xyz",
            HasInstapaperClientSecret = true,
            PublicBaseUrl = "https://rss.example.com",
            OauthRedirectUri = "https://rss.example.com/api/instapaper/callback",
        });
        (await StoredSecretAsync()).Should().Be("secret_abc", "stored encrypted, decryptable server-side");
    }

    [Fact]
    public async Task Settings_OmittedSecret_KeepsTheExistingOne()
    {
        await PutSettingsAsync("client_xyz", "secret_abc", null);

        (await PutSettingsAsync("client_renamed", null, null)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await StoredSecretAsync()).Should().Be("secret_abc");
        (await _admin.GetFromJsonAsync<AdminSettingsResponse>("/api/admin/settings"))!.InstapaperClientId.Should().Be("client_renamed");
    }

    [Fact]
    public async Task Settings_BlankClientId_DisablesOAuthAndClearsTheSecret()
    {
        await PutSettingsAsync("client_xyz", "secret_abc", "https://rss.example.com");

        (await PutSettingsAsync("  ", null, "")).StatusCode.Should().Be(HttpStatusCode.OK);

        var settings = await _admin.GetFromJsonAsync<AdminSettingsResponse>("/api/admin/settings");
        settings.Should().BeEquivalentTo(new AdminSettingsResponse());
        (await StoredSecretAsync()).Should().BeNull();
    }

    [Theory]
    [InlineData("client_xyz", null, null, "instapaperClientSecret")] // ID with no secret on file
    [InlineData(null, "secret", null, "instapaperClientId")]
    [InlineData(null, null, "https://rss.example.com/sub", "publicBaseUrl")]
    public async Task Settings_Invalid_Returns400AndChangesNothing(string? clientId, string? secret, string? url, string field)
    {
        var response = await PutSettingsAsync(clientId, secret, url);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal(field);
        (await _admin.GetFromJsonAsync<AdminSettingsResponse>("/api/admin/settings")).Should().BeEquivalentTo(new AdminSettingsResponse());
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private async Task<string> CreateInviteAsync() =>
        (await (await _admin.PostAsJsonAsync("/api/invites", new CreateInviteRequest())).Content
            .ReadFromJsonAsync<CreateInviteResponse>())!.InviteToken;

    private static Task<HttpResponseMessage> RegisterAsync(
        HttpClient client, string token, string username, string password = TestWebApplicationFactory.DefaultPassword) =>
        client.PostAsJsonAsync("/api/auth/register-with-token",
            new RegisterRequest { InviteToken = token, Username = username, Password = password });

    private static Task<HttpResponseMessage> LoginAsync(
        HttpClient client, string username, string password = TestWebApplicationFactory.DefaultPassword) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Username = username, Password = password });

    private static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> host, string username)
    {
        var client = host.CreateBrowserClient();
        (await LoginAsync(client, username)).EnsureSuccessStatusCode();
        return client;
    }

    private Task<HttpResponseMessage> PutSettingsAsync(string? clientId, string? secret, string? url) =>
        _admin.PutAsJsonAsync("/api/admin/settings", new UpdateAdminSettingsRequest
        {
            InstapaperClientId = clientId,
            InstapaperClientSecret = secret,
            PublicBaseUrl = url,
        });

    private async Task<string?> StoredSecretAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var stored = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.SingleAsync())
            .EncryptedInstapaperClientSecret;
        return stored is null ? null : scope.ServiceProvider.GetRequiredService<ITokenEncryptionService>().Unprotect(stored);
    }

    private async Task<int> UserCountAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync();
    }

    public void Dispose()
    {
        _admin?.Dispose();
        _factory.Dispose();
    }
}
