using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Health;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class HealthReportTests(DatabaseEngine engine)
{
    ApiHost host = null!;

    [SetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [TearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Is_healthy_after_setup()
    {
        var report = await Report();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.GetProperty("status").GetString(), Is.EqualTo("Healthy"));
            Assert.That(report.GetProperty("instance").GetProperty("endpointName").GetString(), Is.EqualTo("Hikyaku"));
            Assert.That(report.GetProperty("instance").GetProperty("transportType").GetString(), Is.EqualTo("LearningTransport"));
            Assert.That(report.GetProperty("instance").GetProperty("storageType").GetString(), Is.EqualTo(engine.ToString()));
            Assert.That(report.GetProperty("transport").GetProperty("endpointStarted").GetBoolean(), Is.True);
            Assert.That(report.GetProperty("database").GetProperty("reachable").GetBoolean(), Is.True);
            Assert.That(report.GetProperty("database").GetProperty("pendingScripts").GetArrayLength(), Is.Zero);
            Assert.That(report.GetProperty("secrets").GetProperty("status").GetString(), Is.EqualTo("Healthy"));
            Assert.That(report.GetProperty("errorQueue").GetProperty("unacknowledged").GetInt32(), Is.Zero);
        }
    }

    [Test]
    public async Task Is_unhealthy_while_schema_scripts_are_pending()
    {
        await host.Use(db => db.Database.ExecuteSqlRawAsync(engine == DatabaseEngine.PostgreSQL
            ? $"""DELETE FROM "{host.Schema}"."SchemaVersions" WHERE "Version" = 3"""
            : $"DELETE FROM [{host.Schema}].[SchemaVersions] WHERE [Version] = 3"));

        var report = await Report();
        var database = report.GetProperty("database");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.GetProperty("status").GetString(), Is.EqualTo("Unhealthy"));
            Assert.That(database.GetProperty("status").GetString(), Is.EqualTo("Unhealthy"));
            Assert.That(database.GetProperty("pendingScripts").EnumerateArray().Select(s => s.GetString()), Is.EqualTo(new[] { "0003_AuditLog" }));
            Assert.That(database.GetProperty("description").GetString(), Does.Contain("--setup"));
        }
    }

    [Test]
    public async Task Is_degraded_while_error_queue_entries_are_unacknowledged()
    {
        await host.Use(db =>
        {
            db.ErrorQueueEntries.Add(new ErrorQueueEntry { MessageId = "message-1", Kind = ErrorQueueEntryKind.Event, MovedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });

        var report = await Report();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.GetProperty("status").GetString(), Is.EqualTo("Degraded"));
            Assert.That(report.GetProperty("errorQueue").GetProperty("unacknowledged").GetInt32(), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Shows_the_deliveries_of_each_destination()
    {
        var failing = await CreateDestination("failing");
        var working = await CreateDestination("working");
        var now = DateTimeOffset.UtcNow;
        await Record(
            Delivery(failing, DeliveryOutcome.Rejected, now.AddDays(-2)),
            Delivery(failing, DeliveryOutcome.Delivered, now.AddHours(-3)),
            Delivery(failing, DeliveryOutcome.Rejected, now.AddHours(-2)),
            Delivery(failing, DeliveryOutcome.Exhausted, now.AddMinutes(-30)),
            Delivery(failing, DeliveryOutcome.Blocked, now.AddMinutes(-20)),
            Delivery(failing, DeliveryOutcome.Skipped, now.AddMinutes(-15)),
            Delivery(failing, DeliveryOutcome.Rejected, now.AddMinutes(-10)),
            Delivery(failing, DeliveryOutcome.Rejected, now.AddMinutes(-5)),
            Delivery(working, DeliveryOutcome.Rejected, now.AddMinutes(-10)),
            Delivery(working, DeliveryOutcome.Delivered, now.AddMinutes(-5)));

        var report = await Report();
        var deliveries = report.GetProperty("deliveries");
        var destinations = deliveries.GetProperty("destinations").EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.GetProperty("status").GetString(), Is.EqualTo("Degraded"));
            Assert.That(deliveries.GetProperty("description").GetString(), Does.Contain("failing").And.Not.Contain("working"));
            Assert.That(destinations["failing"].GetProperty("consecutiveFailures").GetInt32(), Is.EqualTo(5), "skipped deliveries aren't failures");
            Assert.That(destinations["failing"].GetProperty("lastSuccessAt").GetDateTimeOffset(), Is.EqualTo(now.AddHours(-3)).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(destinations["failing"].GetProperty("lastFailureAt").GetDateTimeOffset(), Is.EqualTo(now.AddMinutes(-5)).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(Counts(destinations["failing"].GetProperty("lastHour")), Is.EqualTo(new Dictionary<string, int> { ["Blocked"] = 1, ["Exhausted"] = 1, ["Rejected"] = 2, ["Skipped"] = 1 }));
            Assert.That(Counts(destinations["failing"].GetProperty("last24Hours")), Is.EqualTo(new Dictionary<string, int> { ["Blocked"] = 1, ["Delivered"] = 1, ["Exhausted"] = 1, ["Rejected"] = 3, ["Skipped"] = 1 }));
            Assert.That(destinations["working"].GetProperty("consecutiveFailures").GetInt32(), Is.Zero);
        }
    }

    [Test]
    public async Task Counts_the_throttled_deliveries_still_waiting_for_their_slot()
    {
        var destination = await CreateDestination("throttled");
        var now = DateTimeOffset.UtcNow;
        await Record(
            Throttled(destination, now.AddMinutes(-10), scheduledFor: now.AddMinutes(-5)),
            Throttled(destination, now.AddMinutes(-1), scheduledFor: now.AddMinutes(5)),
            Throttled(destination, now.AddMinutes(-1), scheduledFor: now.AddMinutes(10)));

        var report = await Report();
        var deliveries = report.GetProperty("deliveries").GetProperty("destinations").EnumerateArray().Single(d => d.GetProperty("name").GetString() == "throttled");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deliveries.GetProperty("waiting").GetInt32(), Is.EqualTo(2), "a slot that passed has been sent");
            Assert.That(deliveries.GetProperty("waitingUntil").GetDateTimeOffset(), Is.EqualTo(now.AddMinutes(10)).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(deliveries.GetProperty("consecutiveFailures").GetInt32(), Is.Zero, "throttling isn't a failure");
        }
    }

    async Task<JsonElement> Report()
    {
        // A fresh report, rather than the one the background checks made before the test changed anything
        await host.Services.GetRequiredService<HealthMonitor>().Check(CancellationToken.None);
        return await host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/health-report", UriKind.Relative));
    }

    async Task<Guid> CreateDestination(string name)
    {
        using var response = await host.Client.PostAsJsonAsync(new Uri("/api/destinations", UriKind.Relative), new { name, type = "Webhook", url = "https://receiver.example.com/hooks/s3cret" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    async Task Record(params DeliveryLogEntry[] entries) => await host.Use(db =>
    {
        db.DeliveryLog.AddRange(entries);
        return db.SaveChangesAsync();
    });

    static DeliveryLogEntry Delivery(Guid destination, DeliveryOutcome outcome, DateTimeOffset recordedAt) => new()
    {
        NotificationId = Guid.NewGuid(),
        DestinationId = destination,
        EventType = "MessageFailed",
        Outcome = outcome,
        Attempt = 1,
        RecordedAt = recordedAt,
    };

    static DeliveryLogEntry Throttled(Guid destination, DateTimeOffset recordedAt, DateTimeOffset scheduledFor)
    {
        var entry = Delivery(destination, DeliveryOutcome.Throttled, recordedAt);
        entry.ScheduledFor = scheduledFor;
        return entry;
    }

    static Dictionary<string, int> Counts(JsonElement counts) =>
        counts.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToDictionary(p => p.Name, p => p.Value.GetInt32());
}
