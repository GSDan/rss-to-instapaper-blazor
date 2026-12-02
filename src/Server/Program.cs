using System.Text.Json.Serialization;
using RssToInstapaper.Server.Configuration;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Provisioning;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Users;

var builder = WebApplication.CreateBuilder(args);

var storage = builder.Services.AddStorage(builder.Configuration, builder.Environment);
builder.Services.AddPersistence(storage);
builder.Services.AddSecretEncryption(storage);
builder.Services.AddReverseProxySupport(builder.Configuration);
builder.Services.AddAppIdentity();
builder.Services.AddApiAntiforgery();
builder.Services.AddInstapaper(builder.Configuration);
builder.Services.AddFeeds();
builder.Services.AddIngestion(builder.Configuration);
builder.Services.AddAuthRateLimiting(builder.Configuration);
builder.Services.AddSingleton<ISystemStateService, SystemStateService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

// specs/03-api-contracts.md: camelCase JSON (the default) with enums as strings.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

await app.Services.MigrateDatabaseAsync();

// First: everything after this must see the client's real scheme and IP (Secure cookies, rate limiting).
app.UseForwardedHeaders();

app.UseMiddleware<SecurityHeadersMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}

// While unprovisioned, API routes other than /api/bootstrap/* return 428.
app.UseMiddleware<ProvisioningGateMiddleware>();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// After auth: tokens are user-bound, and unauthenticated calls should get 401 rather than 400.
app.UseMiddleware<ApiAntiforgeryMiddleware>();

// Authorization is deny-by-default (fallback policy), so public endpoints opt out explicitly.

// Serves the referenced Client project's wwwroot and _framework files (fingerprinted, compressed).
app.MapStaticAssets().AllowAnonymous();

app.MapHealthChecks("/healthz").AllowAnonymous();

app.MapBootstrapEndpoints();
app.MapAuthEndpoints();
app.MapInviteEndpoints();
app.MapUserEndpoints();
app.MapInstapaperEndpoints();
app.MapFeedEndpoints();
app.MapAdminEndpoints();

// Unknown API routes must 404 rather than fall through to the SPA.
app.Map("/api/{**path}", () => Results.NotFound()).AllowAnonymous();

app.MapFallbackToFile("index.html").AllowAnonymous();

await app.RunAsync();

public partial class Program;
