using RssToInstapaper.Server.Configuration;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Security;

var builder = WebApplication.CreateBuilder(args);

var storage = builder.Services.AddStorage(builder.Configuration, builder.Environment);
builder.Services.AddPersistence(storage);
builder.Services.AddSecretEncryption(storage);
builder.Services.AddHealthChecks();

var app = builder.Build();

await app.Services.MigrateDatabaseAsync();

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}

// Serves the referenced Client project's wwwroot and _framework files (fingerprinted, compressed).
app.MapStaticAssets();

app.MapHealthChecks("/healthz");

// Unknown API routes must 404 rather than fall through to the SPA.
app.Map("/api/{**path}", () => Results.NotFound());

app.MapFallbackToFile("index.html");

await app.RunAsync();

public partial class Program;
