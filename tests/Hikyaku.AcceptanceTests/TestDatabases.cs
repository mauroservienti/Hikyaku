using Microsoft.Data.SqlClient;
using NUnit.Framework;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

using Hikyaku.Storage;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// One PostgreSQL and one SQL Server container for every test in this assembly, started together. Each scenario
/// uses its own schema.
/// </summary>
[SetUpFixture]
public sealed class TestDatabases
{
    const string SqlServerDatabase = "hikyaku";

    static PostgreSqlContainer? postgreSql;
    static MsSqlContainer? sqlServer;
    static string? sqlServerConnectionString;

    public static string ConnectionString(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.PostgreSQL => postgreSql?.GetConnectionString(),
        DatabaseEngine.SQLServer => sqlServerConnectionString,
        _ => null,
    } ?? throw new InvalidOperationException($"The {engine} container isn't running.");

    public static StorageConnectionFactory Storage(DatabaseEngine engine) => new(engine, ConnectionString(engine));

    /// <summary>
    /// A SQL Server transport connection string with a new queue schema, in ServiceControl's format. The subscription
    /// table goes in that schema too, so scenarios don't receive each other's events.
    /// </summary>
    public static async Task<string> NewQueueSchema()
    {
        var schema = $"queues_{Guid.NewGuid():N}"[..24];
        await using var connection = new SqlConnection(ConnectionString(DatabaseEngine.SQLServer));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE SCHEMA [{schema}]";
        await command.ExecuteNonQueryAsync();

        return $"{ConnectionString(DatabaseEngine.SQLServer)};Queue Schema={schema}";
    }

    /// <summary>The topics the endpoint subscribes to, in the SQL Server transport's subscription table.</summary>
    public static async Task<IReadOnlyList<string>> SubscribedTopics(string transportConnectionString, string endpoint)
    {
        var schema = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = transportConnectionString }["Queue Schema"];
        await using var connection = new SqlConnection(ConnectionString(DatabaseEngine.SQLServer));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Topic FROM [{schema}].[SubscriptionRouting] WHERE Endpoint = @endpoint";
        command.Parameters.AddWithValue("@endpoint", endpoint);

        var topics = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            topics.Add(reader.GetString(0));
        }

        return topics;
    }

    public static string NewSchema() => $"acceptance_{Guid.NewGuid():N}"[..24];

    [OneTimeSetUp]
    public async Task Start()
    {
        postgreSql = new PostgreSqlBuilder("postgres:18").Build();
        sqlServer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await Task.WhenAll(postgreSql.StartAsync(), sqlServer.StartAsync());

        // The container's connection string points at master; tests get a database of their own
        await using (var connection = new SqlConnection(sqlServer.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{SqlServerDatabase}]";
            await command.ExecuteNonQueryAsync();
        }

        sqlServerConnectionString = new SqlConnectionStringBuilder(sqlServer.GetConnectionString()) { InitialCatalog = SqlServerDatabase }.ConnectionString;
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        await TestBroker.Stop();
        await TestServiceBus.Stop();

        if (postgreSql is not null)
        {
            await postgreSql.DisposeAsync();
        }

        if (sqlServer is not null)
        {
            await sqlServer.DisposeAsync();
        }
    }
}
