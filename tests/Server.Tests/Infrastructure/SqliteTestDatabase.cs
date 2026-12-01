using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Persistence;

namespace RssToInstapaper.Server.Tests.Infrastructure;

/// <summary>
/// An in-memory SQLite database with all migrations applied. The database lives as long as
/// <see cref="Connection"/> stays open, so every context from <see cref="CreateContext"/> sees the same data.
/// </summary>
public sealed class SqliteTestDatabase : IDisposable
{
    // Foreign keys are switched on explicitly: EF only enables them itself on connections it opens.
    public const string ConnectionString = "Data Source=:memory:;Foreign Keys=True";

    public SqliteConnection Connection { get; } = new(ConnectionString);

    public SqliteTestDatabase()
    {
        Connection.Open();
        using var db = CreateContext();
        db.Database.Migrate();
    }

    public AppDbContext CreateContext() => new(Options(Connection));

    public static DbContextOptions<AppDbContext> Options(SqliteConnection connection)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseAppSqlite(connection);
        return builder.Options;
    }

    public void Dispose() => Connection.Dispose();
}
