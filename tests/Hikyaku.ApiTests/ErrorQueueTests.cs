using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class ErrorQueueTests(DatabaseEngine engine)
{
    static readonly DateTimeOffset MovedAt = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    ApiHost host = null!;

    [SetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [TearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Shows_what_was_recorded()
    {
        var destination = Guid.NewGuid();
        var notification = Guid.NewGuid();
        await Record(new ErrorQueueEntry
        {
            MessageId = "message-1",
            Kind = ErrorQueueEntryKind.Delivery,
            MessageType = "Hikyaku.Messaging.ForwardNotification",
            MovedAt = MovedAt,
            DestinationId = destination,
            NotificationId = notification,
            EventType = "MessageFailed",
            ExceptionType = "System.Net.Http.HttpRequestException",
            ExceptionMessage = "Connection refused",
        });

        var entry = (await List()).Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.GetProperty("messageId").GetString(), Is.EqualTo("message-1"));
            Assert.That(entry.GetProperty("kind").GetString(), Is.EqualTo("Delivery"));
            Assert.That(entry.GetProperty("messageType").GetString(), Is.EqualTo("Hikyaku.Messaging.ForwardNotification"));
            Assert.That(entry.GetProperty("movedAt").GetDateTimeOffset(), Is.EqualTo(MovedAt));
            Assert.That(entry.GetProperty("destinationId").GetGuid(), Is.EqualTo(destination));
            Assert.That(entry.GetProperty("notificationId").GetGuid(), Is.EqualTo(notification));
            Assert.That(entry.GetProperty("eventType").GetString(), Is.EqualTo("MessageFailed"));
            Assert.That(entry.GetProperty("exceptionType").GetString(), Is.EqualTo("System.Net.Http.HttpRequestException"));
            Assert.That(entry.GetProperty("exceptionMessage").GetString(), Is.EqualTo("Connection refused"));
            Assert.That(entry.GetProperty("acknowledgedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    [Test]
    public async Task Filters_by_kind_and_acknowledgement()
    {
        var delivery = await Record(Entry(ErrorQueueEntryKind.Delivery));
        var @event = await Record(Entry(ErrorQueueEntryKind.Event));
        var acknowledged = await Record(Entry(ErrorQueueEntryKind.Event));
        (await Acknowledge(acknowledged)).Dispose();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Ids(await List()), Is.EqualTo(new[] { @event, delivery }), "unacknowledged by default");
            Assert.That(Ids(await List("kind=Event")), Is.EqualTo(new[] { @event }));
            Assert.That(Ids(await List("acknowledged=true")), Is.EqualTo(new[] { acknowledged }));
        }
    }

    [Test]
    public async Task Pages_from_the_newest_entry()
    {
        for (var i = 0; i < 5; i++)
        {
            await Record(Entry(ErrorQueueEntryKind.Event));
        }

        var first = await host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/error-queue?limit=2", UriKind.Relative));
        var next = first.GetProperty("next").GetInt64();
        var second = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/error-queue?limit=2&before={next}", UriKind.Relative));

        var ids = Ids([.. first.GetProperty("entries").EnumerateArray(), .. second.GetProperty("entries").EnumerateArray()]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ids, Has.Count.EqualTo(4));
            Assert.That(ids, Is.Ordered.Descending);
            Assert.That(ids, Is.Unique);
        }
    }

    [Test]
    public async Task Acknowledges_an_entry_and_audits_it()
    {
        var id = await Record(Entry(ErrorQueueEntryKind.Delivery));

        using var response = await Acknowledge(id);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var audit = await host.Use(db => db.AuditLog.ToListAsync());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("acknowledgedAt").ValueKind, Is.EqualTo(JsonValueKind.String));
            Assert.That(body.GetProperty("acknowledgedBy").GetString(), Is.EqualTo("anonymous"));
            Assert.That(audit, Has.Count.EqualTo(1));
            Assert.That(audit[0].Action, Is.EqualTo(AuditAction.Acknowledged));
            Assert.That(audit[0].EntityType, Is.EqualTo("ErrorQueueEntry"));
            Assert.That(audit[0].EntityId, Is.EqualTo(id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    [Test]
    public async Task Keeps_the_first_acknowledgement()
    {
        var id = await Record(Entry(ErrorQueueEntryKind.Delivery));

        using var first = await Acknowledge(id);
        var firstAt = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledgedAt").GetDateTimeOffset();
        using var second = await Acknowledge(id);
        var secondAt = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acknowledgedAt").GetDateTimeOffset();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(secondAt, Is.EqualTo(firstAt));
            Assert.That(await host.Use(db => db.AuditLog.CountAsync()), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Answers_404_for_an_unknown_entry()
    {
        using var response = await Acknowledge(long.MaxValue);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(await host.Use(db => db.AuditLog.CountAsync()), Is.Zero);
        }
    }

    [TestCase("limit=0")]
    [TestCase("limit=501")]
    [TestCase("kind=Other")]
    public async Task Rejects_invalid_filters(string query)
    {
        using var response = await host.Client.GetAsync(new Uri($"/api/error-queue?{query}", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    static ErrorQueueEntry Entry(ErrorQueueEntryKind kind) => new() { MessageId = Guid.NewGuid().ToString(), Kind = kind, MovedAt = MovedAt };

    async Task<long> Record(ErrorQueueEntry entry) => await host.Use(async db =>
    {
        db.ErrorQueueEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry.Id;
    });

    Task<HttpResponseMessage> Acknowledge(long id) =>
        host.Client.PostAsync(new Uri($"/api/error-queue/{id}/acknowledge", UriKind.Relative), null);

    async Task<List<JsonElement>> List(string query = "")
    {
        var page = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/error-queue?{query}", UriKind.Relative));
        return [.. page.GetProperty("entries").EnumerateArray()];
    }

    static List<long> Ids(List<JsonElement> entries) => [.. entries.Select(e => e.GetProperty("id").GetInt64())];
}
