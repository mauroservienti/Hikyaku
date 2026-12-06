using Hikyaku.Api.AuditLog;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
