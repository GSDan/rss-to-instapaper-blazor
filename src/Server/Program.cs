using RssToInstapaper.Server.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddStorage(builder.Configuration, builder.Environment);
builder.Services.AddHealthChecks();

var app = builder.Build();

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

app.Run();

public partial class Program;
