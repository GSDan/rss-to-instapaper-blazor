using RssToInstapaper.Server;
using RssToInstapaper.Server.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRssToInstapaperCore(builder.Configuration, builder.Environment);

var app = builder.Build();

await app.Services.MigrateDatabaseAsync();

app.UseRssToInstapaperCoreMiddleware();
app.MapRssToInstapaperCoreEndpoints();
app.MapRssToInstapaperFallback();

await app.RunAsync();

public partial class Program;
