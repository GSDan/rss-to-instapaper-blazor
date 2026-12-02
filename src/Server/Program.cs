using System.Text.Json.Serialization;
using RssToInstapaper.Server.Configuration;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Provisioning;
using RssToInstapaper.Server.Security;

var builder = WebApplication.CreateBuilder(args);

var storage = builder.Services.AddStorage(builder.Configuration, builder.Environment);
builder.Services.AddPersistence(storage);
builder.Services.AddSecretEncryption(storage);
builder.Services.AddAppIdentity();
builder.Services.AddApiAntiforgery();
builder.Services.AddSingleton<ISystemStateService, SystemStateService>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

// specs/03-api-contracts.md: camelCase JSON (the default) with enums as strings.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

await app.Services.MigrateDatabaseAsync();

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}

// While unprovisioned, API routes other than /api/bootstrap/* return 428.
app.UseMiddleware<ProvisioningGateMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

// After auth: tokens are user-bound, and unauthenticated calls should get 401 rather than 400.
app.UseMiddleware<ApiAntiforgeryMiddleware>();

// Serves the referenced Client project's wwwroot and _framework files (fingerprinted, compressed).
app.MapStaticAssets();

app.MapHealthChecks("/healthz");

app.MapBootstrapEndpoints();

// Unknown API routes must 404 rather than fall through to the SPA.
app.Map("/api/{**path}", () => Results.NotFound());

app.MapFallbackToFile("index.html");

await app.RunAsync();

public partial class Program;
