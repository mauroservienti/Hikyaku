using NUnit.Framework;
using Testcontainers.PostgreSql;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// One PostgreSQL container for every test in this assembly. Each scenario uses its own schema.
/// </summary>
[SetUpFixture]
public sealed class PostgreSqlDatabase
{
    static PostgreSqlContainer? container;

    public static string ConnectionString => container?.GetConnectionString() ?? throw new InvalidOperationException("The PostgreSQL container isn't running.");

    public static string NewSchema() => $"acceptance_{Guid.NewGuid():N}"[..24];

    [OneTimeSetUp]
    public async Task Start()
    {
        container = new PostgreSqlBuilder("postgres:18").Build();
        await container.StartAsync();
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }
    }
}
