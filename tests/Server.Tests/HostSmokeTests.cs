using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;

namespace RssToInstapaper.Server.Tests;

public sealed class HostSmokeTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public HostSmokeTests(TestWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Healthz_ReturnsHealthy()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/healthz");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }

    [Fact]
    public async Task UnknownApiRoute_Returns404_InsteadOfSpaFallback()
    {
        await _factory.ProvisionAsync(); // otherwise the provisioning gate answers 428 first
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ClientRoute_ServesBlazorIndexHtml()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/feeds/some-id");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync()).Should().Contain("<div id=\"app\">");
    }

    [Fact]
    public async Task BlazorFrameworkScript_ReferencedByIndexHtml_IsServed()
    {
        var client = _factory.CreateClient();
        var html = await client.GetStringAsync("/");

        var match = Regex.Match(html, "<script src=\"(?<src>_framework/blazor\\.webassembly[^\"]*\\.js)\"");
        match.Success.Should().BeTrue("index.html should reference the Blazor WebAssembly script");

        var response = await client.GetAsync("/" + match.Groups["src"].Value);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Startup_AppliesMigrations()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotBeEmpty();
    }

    [Fact]
    public void Startup_RegistersTokenEncryption()
    {
        var service = _factory.Services.GetRequiredService<ITokenEncryptionService>();

        service.Unprotect(service.Protect("secret")).Should().Be("secret");
    }

    [Fact]
    public void Startup_CreatesDataAndKeyDirectories()
    {
        _ = _factory.Server; // force host start

        Directory.Exists(_factory.DataDirectory).Should().BeTrue();
        Directory.Exists(Path.Combine(_factory.DataDirectory, "keys")).Should().BeTrue();
    }
}
