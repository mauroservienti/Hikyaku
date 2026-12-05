using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Hikyaku.Storage.Tests;

public class HikyakuDbContextTests
{
    string schema = "";
    StorageConnectionFactory storage = null!;

    [SetUp]
    public async Task SetUp()
    {
        schema = PostgreSqlDatabase.NewSchema();
        storage = new StorageConnectionFactory(DatabaseEngine.PostgreSQL, PostgreSqlDatabase.ConnectionString);
        await SchemaInstaller.Install(storage, schema, commandTimeout: 30);
    }

    [TearDown]
    public async Task TearDown() => await storage.DisposeAsync();

    [Test]
    public async Task Round_trips_destinations_and_rules_in_the_configured_schema()
    {
        var destinationId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, connection))
        {
            var destination = new Destination
            {
                Id = destinationId,
                Name = "Ops Zap",
                Type = DestinationType.Zapier,
                Enabled = true,
                EncryptedUrl = "ciphertext",
                CreatedAt = now,
                UpdatedAt = now,
            };
            destination.Rules.Add(new Rule
            {
                Id = Guid.NewGuid(),
                Enabled = true,
                EventTypes = ["MessageFailed", "HeartbeatStopped"],
                EndpointPattern = "Sales.*",
                CreatedAt = now,
                UpdatedAt = now,
            });
            context.Destinations.Add(destination);
            await context.SaveChangesAsync();
        }

        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, connection))
        {
            var loaded = await context.Destinations.Include(d => d.Rules).SingleAsync(d => d.Id == destinationId);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(loaded.Type, Is.EqualTo(DestinationType.Zapier));
                Assert.That(loaded.Rules.Single().EventTypes, Is.EqualTo(new[] { "MessageFailed", "HeartbeatStopped" }));
                Assert.That(loaded.Rules.Single().EndpointPattern, Is.EqualTo("Sales.*"));
            }
        }
    }

    [Test]
    public async Task Writes_inside_an_existing_transaction()
    {
        await using var connection = storage.CreateConnection();
        await connection.OpenAsync();

        await using (var transaction = await connection.BeginTransactionAsync())
        await using (var context = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, connection, transaction))
        {
            context.DeliveryLog.Add(new DeliveryLogEntry
            {
                NotificationId = Guid.NewGuid(),
                DestinationId = Guid.NewGuid(),
                EventType = "MessageFailed",
                Outcome = DeliveryOutcome.Delivered,
                Attempt = 1,
                RecordedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        await using var check = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, connection);
        Assert.That(await check.DeliveryLog.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Detects_concurrent_subject_state_updates()
    {
        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, connection))
        {
            context.SubjectStates.Add(new SubjectState { Kind = "FailedMessage", SubjectKey = "1", LastEventType = "MessageFailed", Version = 1, UpdatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }

        await using var firstConnection = storage.CreateConnection();
        await using var secondConnection = storage.CreateConnection();
        await using var first = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, firstConnection);
        await using var second = HikyakuDbContext.Create(DatabaseEngine.PostgreSQL, schema, secondConnection);

        var firstState = await first.SubjectStates.SingleAsync();
        var secondState = await second.SubjectStates.SingleAsync();

        firstState.LastEventType = "MessageFailureResolvedByRetry";
        firstState.Version++;
        await first.SaveChangesAsync();

        secondState.LastEventType = "MessageFailureResolvedManually";
        secondState.Version++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }
}
