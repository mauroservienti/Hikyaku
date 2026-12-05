using Hikyaku.Configuration;

namespace Hikyaku.Storage;

/// <summary>
/// Creates Hikyaku's schema in setup mode, before the NServiceBus installers create the outbox table in it.
/// </summary>
static class DatabaseSchema
{
    public static async Task CreateIfMissing(StorageConnectionFactory storage, string schema, int commandTimeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storage);

        await using var connection = storage.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandTimeout = commandTimeout;
        command.CommandText = CreateSchemaSql(storage.StorageType, schema);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string CreateSchemaSql(DatabaseEngine engine, string schema) => engine switch
    {
        DatabaseEngine.PostgreSQL => $"CREATE SCHEMA IF NOT EXISTS {QuotePostgres(schema)}",
        DatabaseEngine.SQLServer => $"IF SCHEMA_ID(N'{schema.Replace("'", "''", StringComparison.Ordinal)}') IS NULL EXEC(N'CREATE SCHEMA {QuoteSqlServer(schema).Replace("'", "''", StringComparison.Ordinal)}')",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null),
    };

    static string QuotePostgres(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    static string QuoteSqlServer(string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";
}
