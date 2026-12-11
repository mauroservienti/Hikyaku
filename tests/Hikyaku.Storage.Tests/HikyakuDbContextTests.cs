using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Hikyaku.Storage.Tests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class HikyakuDbContextTests(DatabaseEngine engine)
{
    string schema = "";
    StorageConnectionFactory storage = null!;

    [SetUp]
    public async Task SetUp()
    {
        schema = TestDatabases.NewSchema();
        storage = TestDatabases.Storage(engine);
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
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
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
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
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
        await using (var context = HikyakuDbContext.Create(engine, schema, connection, transaction))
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

        await using var check = HikyakuDbContext.Create(engine, schema, connection);
        Assert.That(await check.DeliveryLog.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Detects_concurrent_subject_state_updates()
    {
        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
        {
            context.SubjectStates.Add(new SubjectState { Kind = "FailedMessage", SubjectKey = "1", LastEventType = "MessageFailed", Version = 1, UpdatedAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }

        await using var firstConnection = storage.CreateConnection();
        await using var secondConnection = storage.CreateConnection();
        await using var first = HikyakuDbContext.Create(engine, schema, firstConnection);
        await using var second = HikyakuDbContext.Create(engine, schema, secondConnection);

        var firstState = await first.SubjectStates.SingleAsync();
        var secondState = await second.SubjectStates.SingleAsync();

        firstState.LastEventType = "MessageFailureResolvedByRetry";
        firstState.Version++;
        await first.SaveChangesAsync();

        secondState.LastEventType = "MessageFailureResolvedManually";
        secondState.Version++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Test]
    public async Task Round_trips_audit_log_entries()
    {
        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
        {
            context.AuditLog.Add(new AuditLogEntry
            {
                OccurredAt = DateTimeOffset.UtcNow,
                SubjectId = "user-1",
                SubjectName = "Ada",
                Action = AuditAction.Updated,
                EntityType = "Destination",
                EntityId = Guid.NewGuid().ToString(),
                ChangedFields = ["Name", "Url"],
            });
            await context.SaveChangesAsync();
        }

        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
        {
            var entry = await context.AuditLog.SingleAsync();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(entry.Action, Is.EqualTo(AuditAction.Updated));
                Assert.That(entry.ChangedFields, Is.EqualTo(new[] { "Name", "Url" }));
            }
        }
    }

    [Test]
    public async Task Round_trips_a_destination_rate_limit_and_its_absence()
    {
        var throttled = NewDestination("Throttled");
        throttled.RateLimit = new RateLimit(20, TimeSpan.FromMinutes(10), RateLimitMode.Throttle, TimeSpan.FromHours(24));
        var suppressed = NewDestination("Suppressed");
        suppressed.RateLimit = new RateLimit(5, TimeSpan.FromSeconds(90), RateLimitMode.Suppress, MaxDelay: null);
        var unlimited = NewDestination("Unlimited");

        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
        {
            context.Destinations.AddRange(throttled, suppressed, unlimited);
            await context.SaveChangesAsync();
        }

        await using (var connection = storage.CreateConnection())
        await using (var context = HikyakuDbContext.Create(engine, schema, connection))
        {
            var loaded = await context.Destinations.AsNoTracking().ToDictionaryAsync(d => d.Name, d => d.RateLimit);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(loaded["Throttled"], Is.EqualTo(throttled.RateLimit));
                Assert.That(loaded["Suppressed"], Is.EqualTo(suppressed.RateLimit));
                Assert.That(loaded["Unlimited"], Is.Null);
            }
        }
    }

    [Test]
    public async Task Recognizes_a_duplicate_destination_name_as_a_unique_violation()
    {
        await using var connection = storage.CreateConnection();
        await using var context = HikyakuDbContext.Create(engine, schema, connection);
        context.Destinations.Add(NewDestination("Ops"));
        await context.SaveChangesAsync();

        context.Destinations.Add(NewDestination("Ops"));
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.That(StorageErrors.IsUniqueViolation(exception!), Is.True);
    }

    [Test]
    public async Task Does_not_take_other_errors_for_a_unique_violation()
    {
        await using var connection = storage.CreateConnection();
        await using var context = HikyakuDbContext.Create(engine, schema, connection);
        context.Rules.Add(new Rule { Id = Guid.NewGuid(), DestinationId = Guid.NewGuid(), EventTypes = ["MessageFailed"] });

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.That(StorageErrors.IsUniqueViolation(exception!), Is.False);
    }

    static Destination NewDestination(string name) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        EncryptedUrl = "ciphertext",
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };
}
