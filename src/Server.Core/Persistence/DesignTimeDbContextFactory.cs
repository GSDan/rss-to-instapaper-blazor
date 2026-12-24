using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RssToInstapaper.Server.Persistence;

/// <summary>
/// Used by <c>dotnet ef</c> so migrations can be generated without starting the web host
/// (which would create the /app/data directories from appsettings.json).
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(Options());

    private static DbContextOptions<AppDbContext> Options()
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseAppSqlite("Data Source=design-time.db");
        return builder.Options;
    }
}
