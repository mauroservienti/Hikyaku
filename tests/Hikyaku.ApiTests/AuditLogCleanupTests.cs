using Hikyaku.Api.AuditLog;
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
public class AuditLogCleanupTests(DatabaseEngine engine)
{
    [Test]
    public async Task Deletes_entries_older_than_the_retention()
    {
        await using var host = await ApiHost.Start(engine);
        var now = DateTimeOffset.UtcNow;
        await host.Use(db =>
        {
            db.AuditLog.AddRange(Entry("expired", now.AddDays(-366)), Entry("kept", now.AddDays(-364)));
            return db.SaveChangesAsync();
        });

        await host.Services.GetRequiredService<AuditLogCleanup>().DeleteExpired(CancellationToken.None);

        Assert.That(await host.Use(db => db.AuditLog.Select(e => e.EntityId).ToListAsync()), Is.EqualTo(new[] { "kept" }));
    }

    [Test]
    public async Task Keeps_every_entry_when_cleanup_is_disabled()
    {
        await using var host = await ApiHost.Start(engine);
        await host.Use(db =>
        {
            db.AuditLog.Add(Entry("old", DateTimeOffset.UtcNow.AddDays(-3000)));
            return db.SaveChangesAsync();
        });
        var hostSettings = host.Services.GetRequiredService<HikyakuSettings>();
        var settings = new HikyakuSettings { Database = hostSettings.Database, AuditLog = new AuditLogSettings { Retention = TimeSpan.FromDays(1), CleanupEnabled = false } };
        using var cleanup = new AuditLogCleanup(settings, host.Services.GetRequiredService<StorageConnectionFactory>(), TimeProvider.System, NullLogger<AuditLogCleanup>.Instance);

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(await host.Use(db => db.AuditLog.Select(e => e.EntityId).ToListAsync()), Is.EqualTo(new[] { "old" }));
    }

    static AuditLogEntry Entry(string entityId, DateTimeOffset occurredAt) => new()
    {
        OccurredAt = occurredAt,
        SubjectId = "user-1",
        SubjectName = "Ada",
        Action = AuditAction.Updated,
        EntityType = "Destination",
        EntityId = entityId,
    };
}
