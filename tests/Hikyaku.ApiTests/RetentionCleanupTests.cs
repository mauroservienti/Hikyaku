using Hikyaku.Configuration;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class RetentionCleanupTests(DatabaseEngine engine)
{
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    ApiHost host = null!;

    [SetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [TearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Deletes_failed_message_states_older_than_the_retention()
    {
        await Seed(db => db.SubjectStates.AddRange(
            State(SubjectStateTracker.FailedMessageKind, "expired", Now.AddDays(-46)),
            State(SubjectStateTracker.FailedMessageKind, "kept", Now.AddDays(-44)),
            State(SubjectStateTracker.EndpointKind, "endpoint", Now.AddDays(-400)),
            State(SubjectStateTracker.CustomCheckKind, "check", Now.AddDays(-400))));

        // The hosted cleanup can get there first, so only the rows left are checked
        await Cleanup().DeleteExpired(CancellationToken.None);

        Assert.That(await host.Use(db => db.SubjectStates.OrderBy(s => s.SubjectKey).Select(s => s.SubjectKey).ToListAsync()), Is.EqualTo(new[] { "check", "endpoint", "kept" }));
    }

    [Test]
    public async Task Deletes_deliveries_older_than_the_retention()
    {
        await Seed(db => db.DeliveryLog.AddRange(Delivery("expired", Now.AddDays(-31)), Delivery("kept", Now.AddDays(-29))));

        // The hosted cleanup can get there first, so only the rows left are checked
        await Cleanup().DeleteExpired(CancellationToken.None);

        Assert.That(await host.Use(db => db.DeliveryLog.Select(d => d.EventType).ToListAsync()), Is.EqualTo(new[] { "kept" }));
    }

    [Test]
    public async Task Deletes_acknowledged_error_queue_entries_older_than_the_delivery_log_retention()
    {
        await Seed(db => db.ErrorQueueEntries.AddRange(
            ErrorQueueEntry("expired", movedAt: Now.AddDays(-60), acknowledgedAt: Now.AddDays(-31)),
            ErrorQueueEntry("recently acknowledged", movedAt: Now.AddDays(-60), acknowledgedAt: Now.AddDays(-29)),
            ErrorQueueEntry("unacknowledged", movedAt: Now.AddDays(-400), acknowledgedAt: null)));

        // The hosted cleanup can get there first, so only the rows left are checked
        await Cleanup().DeleteExpired(CancellationToken.None);

        Assert.That(await host.Use(db => db.ErrorQueueEntries.OrderBy(e => e.MessageId).Select(e => e.MessageId).ToListAsync()), Is.EqualTo(new[] { "recently acknowledged", "unacknowledged" }));
    }

    [Test]
    public async Task Deletes_audit_log_entries_older_than_the_retention()
    {
        await Seed(db => db.AuditLog.AddRange(AuditEntry("expired", Now.AddDays(-366)), AuditEntry("kept", Now.AddDays(-364))));

        // The hosted cleanup can get there first, so only the rows left are checked
        await Cleanup().DeleteExpired(CancellationToken.None);

        Assert.That(await host.Use(db => db.AuditLog.Select(e => e.EntityId).ToListAsync()), Is.EqualTo(new[] { "kept" }));
    }

    [Test]
    public async Task Uses_the_configured_retentions()
    {
        await Seed(db =>
        {
            db.SubjectStates.Add(State(SubjectStateTracker.FailedMessageKind, "state", Now.AddDays(-3)));
            db.DeliveryLog.Add(Delivery("delivery", Now.AddDays(-3)));
            db.ErrorQueueEntries.Add(ErrorQueueEntry("entry", Now.AddDays(-3), Now.AddDays(-3)));
            db.AuditLog.Add(AuditEntry("audit", Now.AddDays(-3)));
        });
        var settings = Settings(settings =>
        {
            settings.SubjectState.Retention = TimeSpan.FromDays(2);
            settings.DeliveryLog.Retention = TimeSpan.FromDays(2);
            settings.AuditLog.Retention = TimeSpan.FromDays(2);
        });

        var deleted = await Cleanup(settings).DeleteExpired(CancellationToken.None);

        Assert.That(deleted, Is.EqualTo(new DeletedRows(1, 1, 1, 1)));
    }

    [Test]
    public async Task Keeps_the_audit_log_when_its_cleanup_is_disabled()
    {
        // The host's own hosted cleanup would otherwise delete the entry first
        await host.DisposeAsync();
        host = await ApiHost.Start(engine, settings: new Dictionary<string, string?> { ["Hikyaku:AuditLog:CleanupEnabled"] = "false" });
        await Seed(db =>
        {
            db.AuditLog.Add(AuditEntry("old", Now.AddDays(-3000)));
            db.DeliveryLog.Add(Delivery("old", Now.AddDays(-3000)));
        });
        using var cleanup = Cleanup(Settings(settings => settings.AuditLog.CleanupEnabled = false));

        await cleanup.StartAsync(CancellationToken.None);
        await WaitUntil(async () => await host.Use(db => db.DeliveryLog.CountAsync()) == 0);
        await cleanup.StopAsync(CancellationToken.None);

        Assert.That(await host.Use(db => db.AuditLog.Select(e => e.EntityId).ToListAsync()), Is.EqualTo(new[] { "old" }), "the other tables are still cleaned up");
    }

    RetentionCleanup Cleanup(HikyakuSettings? settings = null) =>
        settings is null
            ? host.Services.GetRequiredService<RetentionCleanup>()
            : new RetentionCleanup(settings, host.Services.GetRequiredService<StorageConnectionFactory>(), TimeProvider.System, NullLogger<RetentionCleanup>.Instance);

    HikyakuSettings Settings(Action<HikyakuSettings> configure)
    {
        var settings = new HikyakuSettings { Database = host.Services.GetRequiredService<HikyakuSettings>().Database };
        configure(settings);
        return settings;
    }

    async Task Seed(Action<HikyakuDbContext> add) => await host.Use(db =>
    {
        add(db);
        return db.SaveChangesAsync();
    });

    static async Task WaitUntil(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    static SubjectState State(string kind, string key, DateTimeOffset updatedAt) => new() { Kind = kind, SubjectKey = key, LastEventType = "MessageFailed", UpdatedAt = updatedAt };

    static DeliveryLogEntry Delivery(string eventType, DateTimeOffset recordedAt) => new()
    {
        NotificationId = Guid.NewGuid(),
        DestinationId = Guid.NewGuid(),
        EventType = eventType,
        Outcome = DeliveryOutcome.Delivered,
        Attempt = 1,
        RecordedAt = recordedAt,
    };

    static ErrorQueueEntry ErrorQueueEntry(string messageId, DateTimeOffset movedAt, DateTimeOffset? acknowledgedAt) => new()
    {
        MessageId = messageId,
        Kind = ErrorQueueEntryKind.Event,
        MovedAt = movedAt,
        AcknowledgedAt = acknowledgedAt,
        AcknowledgedBy = acknowledgedAt is null ? null : "user-1",
    };

    static AuditLogEntry AuditEntry(string entityId, DateTimeOffset occurredAt) => new()
    {
        OccurredAt = occurredAt,
        SubjectId = "user-1",
        SubjectName = "Ada",
        Action = AuditAction.Updated,
        EntityType = "Destination",
        EntityId = entityId,
    };
}
