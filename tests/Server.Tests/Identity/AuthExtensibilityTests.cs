using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Identity;

/// <summary>Authentication, Identity composition, and display name seams (specs/07-extensibility.md §2.3, specs/05-testing-strategy.md Module M).</summary>
public sealed class AuthExtensibilityTests
{
    private sealed class StubDisplayNameProvider(string? value) : IUserDisplayNameProvider
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken ct) => Task.FromResult(value);
    }

    private static TestWebApplicationFactory CreateFactory(
        bool allowEmailLogin = false,
        bool requireUniqueEmail = false,
        IUserDisplayNameProvider? displayNames = null) =>
        new(services =>
        {
            services.Configure<AuthOptions>(o =>
            {
                o.AllowEmailLogin = allowEmailLogin;
                o.RequireUniqueEmail = requireUniqueEmail;
            });

            if (displayNames is not null)
            {
                services.RemoveAll<IUserDisplayNameProvider>();
                services.AddSingleton(displayNames);
            }
        });

    [Fact]
    public async Task DefaultAuth_RejectsEmailLogin_AndReturnsNullDisplayName()
    {
        using var factory = CreateFactory();
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("alice", configure: u => u.Email = "alice@example.com");
        var client = factory.CreateBrowserClient();

        var emailLogin = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "alice@example.com", Password = TestWebApplicationFactory.DefaultPassword });
        emailLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var usernameLogin = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "alice", Password = TestWebApplicationFactory.DefaultPassword });
        usernameLogin.StatusCode.Should().Be(HttpStatusCode.OK);

        var me = (await client.GetFromJsonAsync<MeResponse>("/api/auth/me"))!;
        me.DisplayName.Should().BeNull();
    }

    [Fact]
    public async Task AllowEmailLogin_ResolvesByEmailCaseInsensitive_AndFallsBackToUsername()
    {
        using var factory = CreateFactory(allowEmailLogin: true);
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("alice", configure: u => u.Email = "alice@example.com");

        var emailClient = factory.CreateBrowserClient();
        var byEmail = await emailClient.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "ALICE@Example.com", Password = TestWebApplicationFactory.DefaultPassword });
        byEmail.StatusCode.Should().Be(HttpStatusCode.OK);

        var usernameClient = factory.CreateBrowserClient();
        var byUsername = await usernameClient.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "alice", Password = TestWebApplicationFactory.DefaultPassword });
        byUsername.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AllowEmailLogin_AntiEnumeration_ReturnsIdentical401ForUnknownWrongAndLocked()
    {
        using var factory = CreateFactory(allowEmailLogin: true);
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("alice", configure: u => u.Email = "alice@example.com");
        await factory.CreateUserAsync("locked", configure: u =>
        {
            u.Email = "locked@example.com";
            u.LockoutEnabled = true;
            u.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        });
        var client = factory.CreateBrowserClient();

        var unknown = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "nobody@example.com", Password = TestWebApplicationFactory.DefaultPassword });
        var wrongPassword = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "alice@example.com", Password = "Wrong-Password-1!" });
        var locked = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "locked@example.com", Password = TestWebApplicationFactory.DefaultPassword });

        unknown.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        wrongPassword.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        locked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var p1 = (await unknown.Content.ReadFromJsonAsync<ProblemDetails>())!;
        var p2 = (await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>())!;
        var p3 = (await locked.Content.ReadFromJsonAsync<ProblemDetails>())!;
        (p1.Title, p1.Detail).Should().Be((p2.Title, p2.Detail));
        (p1.Title, p1.Detail).Should().Be((p3.Title, p3.Detail));
    }

    [Fact]
    public async Task AllowEmailLogin_BootstrapPopulatesAndConfirmsAdminEmail_AndInvitePopulatesUserEmail()
    {
        using var factory = CreateFactory(allowEmailLogin: true);
        var client = factory.CreateBrowserClient();

        var bootstrap = await client.PostAsJsonAsync("/api/bootstrap", new BootstrapRequest
        {
            AdminUsername = "admin@example.com",
            AdminPassword = TestWebApplicationFactory.DefaultPassword,
        });
        bootstrap.StatusCode.Should().Be(HttpStatusCode.OK);

        var inviteResponse = await client.PostAsJsonAsync("/api/invites", new CreateInviteRequest { ExpiresInDays = 7 });
        inviteResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var invite = (await inviteResponse.Content.ReadFromJsonAsync<CreateInviteResponse>())!;

        var inviteeClient = factory.CreateBrowserClient();
        var register = await inviteeClient.PostAsJsonAsync("/api/auth/register-with-token", new RegisterRequest
        {
            InviteToken = invite.InviteToken,
            Username = "invitee@example.com",
            Password = TestWebApplicationFactory.DefaultPassword,
        });
        register.StatusCode.Should().Be(HttpStatusCode.Created);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admin = await db.Users.SingleAsync(u => u.UserName == "admin@example.com");
        admin.Email.Should().Be("admin@example.com");
        admin.EmailConfirmed.Should().BeTrue();

        var invitee = await db.Users.SingleAsync(u => u.UserName == "invitee@example.com");
        invitee.Email.Should().Be("invitee@example.com");
    }

    [Fact]
    public async Task RequireUniqueEmail_RejectsDuplicateEmailAddress()
    {
        using var factory = CreateFactory(allowEmailLogin: true, requireUniqueEmail: true);
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("first", configure: u => u.Email = "shared@example.com");

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var result = await users.CreateAsync(new ApplicationUser { UserName = "second", Email = "SHARED@example.com" },
            TestWebApplicationFactory.DefaultPassword);

        result.Succeeded.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Code == "DuplicateEmail");
    }

    [Theory]
    [InlineData("  Alice Reader  ", "Alice Reader")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public async Task Me_UsesCustomDisplayNameProvider_AndNormalizesWhitespace(string? raw, string? expected)
    {
        using var factory = CreateFactory(displayNames: new StubDisplayNameProvider(raw));
        await factory.ProvisionAsync();
        await factory.CreateUserAsync("alice");
        var client = factory.CreateBrowserClient();
        (await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "alice", Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();

        var me = (await client.GetFromJsonAsync<MeResponse>("/api/auth/me"))!;

        me.Username.Should().Be("alice");
        me.DisplayName.Should().Be(expected);
    }
}
