using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RssToInstapaper.Server.Persistence;

/// <summary>
/// Runs the required PRAGMAs every time EF Core opens a connection (specs/02-data-models.md):
/// WAL journalling so the background worker and API requests don't block each other's reads,
/// and a busy timeout so concurrent writers wait instead of failing with SQLITE_BUSY.
/// </summary>
internal sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    internal const string Pragmas = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";

    public static SqlitePragmaInterceptor Instance { get; } = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
