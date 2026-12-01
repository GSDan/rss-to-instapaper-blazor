using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RssToInstapaper.Server.Persistence;

namespace RssToInstapaper.Server.Tests.Infrastructure;

/// <summary>
/// Hosts the real server with its data directory (DataProtection keys) redirected to a throwaway temp folder
/// and the database swapped for in-memory SQLite. Startup still applies the real migrations to it.
/// </summary>
public sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new(SqliteTestDatabase.ConnectionString);

    public string DataDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "rss-to-instapaper-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Storage:DataDirectory", DataDirectory);

        builder.ConfigureTestServices(services =>
        {
            // Drop the file-backed registration (EF Core 9+ accumulates option configurations, so remove both).
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.RemoveAll<DbContextOptions<AppDbContext>>();

            _connection.Open();
            services.AddDbContext<AppDbContext>(options => options.UseAppSqlite(_connection));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
    }
}
