using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Configuration;

namespace RssToInstapaper.Server.Persistence;

public static class PersistenceExtensions
{
    /// <summary>Registers <see cref="AppDbContext"/> against the SQLite file at <see cref="StorageOptions.DatabasePath"/>.</summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, StorageOptions storage)
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = storage.DatabasePath }.ToString();
        services.AddDbContext<AppDbContext>(options => options.UseAppSqlite(connectionString));
        return services;
    }

    /// <summary>SQLite provider plus the connection-open PRAGMAs. Shared by the host, design-time factory and tests.</summary>
    public static DbContextOptionsBuilder UseAppSqlite(this DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlite(connectionString).AddInterceptors(SqlitePragmaInterceptor.Instance);

    /// <inheritdoc cref="UseAppSqlite(DbContextOptionsBuilder, string)"/>
    public static DbContextOptionsBuilder UseAppSqlite(this DbContextOptionsBuilder options, DbConnection connection) =>
        options.UseSqlite(connection).AddInterceptors(SqlitePragmaInterceptor.Instance);

    /// <summary>Applies pending EF Core migrations. Called once at startup before the host starts listening.</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }
}
