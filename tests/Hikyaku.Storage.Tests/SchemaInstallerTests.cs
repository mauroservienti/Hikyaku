using NUnit.Framework;

namespace Hikyaku.Storage.Tests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class SchemaInstallerTests(DatabaseEngine engine)
{
    [Test]
    public async Task Creates_the_schema_and_tables()
    {
        var schema = TestDatabases.NewSchema();
        await using var storage = TestDatabases.Storage(engine);

        var applied = await SchemaInstaller.Install(storage, schema, commandTimeout: 30);

        Assert.That(applied, Is.EqualTo(new[] { "0001_Initial", "0002_ErrorQueueEntries", "0003_AuditLog", "0004_FailedMessageOrigin", "0005_DestinationRateLimit", "0006_DeliveryLogScheduledFor" }));
        Assert.That(await Tables(storage, schema), Is.SupersetOf(new[] { "Destinations", "Rules", "SubjectStates", "DeliveryLog", "ErrorQueueEntries", "AuditLog", "SchemaVersions" }));
    }

    [Test]
    public async Task Applies_each_script_once()
    {
        var schema = TestDatabases.NewSchema();
        await using var storage = TestDatabases.Storage(engine);

        await SchemaInstaller.Install(storage, schema, commandTimeout: 30);
        var second = await SchemaInstaller.Install(storage, schema, commandTimeout: 30);

        Assert.That(second, Is.Empty);
    }

    [Test]
    public async Task Reports_every_script_pending_before_setup_and_none_after()
    {
        var schema = TestDatabases.NewSchema();
        await using var storage = TestDatabases.Storage(engine);

        var before = await SchemaInstaller.Pending(storage, schema, commandTimeout: 30);
        await SchemaInstaller.Install(storage, schema, commandTimeout: 30);
        var after = await SchemaInstaller.Pending(storage, schema, commandTimeout: 30);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(before, Is.EqualTo(SchemaInstaller.Scripts(engine).Select(script => script.Name)));
            Assert.That(after, Is.Empty);
        }
    }

    [Test]
    public void Scripts_are_numbered_without_gaps()
    {
        var versions = SchemaInstaller.Scripts(engine).Select(script => script.Version).ToArray();

        Assert.That(versions, Is.EqualTo(Enumerable.Range(1, versions.Length)));
    }

    [Test]
    public void Has_the_same_scripts_as_the_other_engine()
    {
        var other = engine == DatabaseEngine.PostgreSQL ? DatabaseEngine.SQLServer : DatabaseEngine.PostgreSQL;

        Assert.That(SchemaInstaller.Scripts(engine).Select(script => script.Name), Is.EqualTo(SchemaInstaller.Scripts(other).Select(script => script.Name)));
    }

    [Test]
    public async Task Refuses_an_engine_without_scripts()
    {
        await using var storage = new StorageConnectionFactory((DatabaseEngine)99, "Server=unused");

        await Assert.ThrowsAsync<NotSupportedException>(() => SchemaInstaller.Install(storage, "hikyaku", commandTimeout: 30));
    }

    static async Task<List<string>> Tables(StorageConnectionFactory storage, string schema)
    {
        await using var connection = storage.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = @schema";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@schema";
        parameter.Value = schema;
        command.Parameters.Add(parameter);

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
