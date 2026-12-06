using Hikyaku.Storage;
using Microsoft.Data.SqlClient;
using NUnit.Framework;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Hikyaku.ApiTests;

/// <summary>
/// One PostgreSQL and one SQL Server container for every test in this assembly, started together. Tests isolate
/// themselves by using their own schema.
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

    public static string NewSchema() => $"test_{Guid.NewGuid():N}"[..20];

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
