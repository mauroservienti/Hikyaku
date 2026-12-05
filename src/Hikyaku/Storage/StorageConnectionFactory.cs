using System.Data.Common;
using Hikyaku.Configuration;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace Hikyaku.Storage;

/// <summary>
/// Creates connections to Hikyaku's database, see docs/design.md section 4.7.
/// </summary>
sealed class StorageConnectionFactory : IAsyncDisposable
{
    readonly NpgsqlDataSource? dataSource;
    readonly string connectionString;

    public StorageConnectionFactory(HikyakuSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        StorageType = settings.StorageType ?? throw new ArgumentException("StorageType is required.", nameof(settings));
        connectionString = settings.Database.ConnectionString;

        if (StorageType == DatabaseEngine.PostgreSQL)
        {
            dataSource = NpgsqlDataSource.Create(connectionString);
        }
    }

    public DatabaseEngine StorageType { get; }

    public DbConnection CreateConnection() => StorageType switch
    {
        DatabaseEngine.PostgreSQL => dataSource!.CreateConnection(),
        DatabaseEngine.SQLServer => new SqlConnection(connectionString),
        _ => throw new InvalidOperationException($"Unsupported storage type {StorageType}."),
    };

    public ValueTask DisposeAsync() => dataSource?.DisposeAsync() ?? ValueTask.CompletedTask;
}
