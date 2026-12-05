using System.Data.Common;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace Hikyaku.Storage;

/// <summary>
/// Creates connections to Hikyaku's database, see docs/design.md section 4.7.
/// </summary>
public sealed class StorageConnectionFactory : IAsyncDisposable
{
    readonly NpgsqlDataSource? dataSource;
    readonly string connectionString;

    public StorageConnectionFactory(DatabaseEngine engine, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        Engine = engine;
        this.connectionString = connectionString;

        if (engine == DatabaseEngine.PostgreSQL)
        {
            dataSource = NpgsqlDataSource.Create(connectionString);
        }
    }

    public DatabaseEngine Engine { get; }

    public DbConnection CreateConnection() => Engine switch
    {
        DatabaseEngine.PostgreSQL => dataSource!.CreateConnection(),
        DatabaseEngine.SQLServer => new SqlConnection(connectionString),
        _ => throw new InvalidOperationException($"Unsupported storage engine {Engine}."),
    };

    public ValueTask DisposeAsync() => dataSource?.DisposeAsync() ?? ValueTask.CompletedTask;
}
