using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class DeliveryLogTests(DatabaseEngine engine)
{
    static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task StartHost() => host = await ApiHost.Start(engine);

    [OneTimeTearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Shows_the_delivery_metadata()
    {
        var destination = Guid.NewGuid();
        var notification = Guid.NewGuid();
        await Record(new DeliveryLogEntry
        {
            NotificationId = notification,
            DestinationId = destination,
            EventType = "MessageFailed",
            Outcome = DeliveryOutcome.Rejected,
            Attempt = 2,
            HttpStatus = 404,
            DurationMs = 120,
            ErrorCategory = "ClientError",
            RecordedAt = Start,
        });

        var entry = (await List($"destination={destination}")).Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.GetProperty("notificationId").GetGuid(), Is.EqualTo(notification));
            Assert.That(entry.GetProperty("destinationId").GetGuid(), Is.EqualTo(destination));
            Assert.That(entry.GetProperty("eventType").GetString(), Is.EqualTo("MessageFailed"));
            Assert.That(entry.GetProperty("outcome").GetString(), Is.EqualTo("Rejected"));
            Assert.That(entry.GetProperty("attempt").GetInt32(), Is.EqualTo(2));
            Assert.That(entry.GetProperty("httpStatus").GetInt32(), Is.EqualTo(404));
            Assert.That(entry.GetProperty("durationMs").GetInt32(), Is.EqualTo(120));
            Assert.That(entry.GetProperty("errorCategory").GetString(), Is.EqualTo("ClientError"));
            Assert.That(entry.GetProperty("recordedAt").GetDateTimeOffset(), Is.EqualTo(Start));
        }
    }

    [Test]
    public async Task Filters_by_outcome_event_type_and_time()
    {
        var destination = Guid.NewGuid();
        await Record(
            Entry(destination, DeliveryOutcome.Delivered, "MessageFailed", Start),
            Entry(destination, DeliveryOutcome.Exhausted, "MessageFailed", Start.AddMinutes(1)),
            Entry(destination, DeliveryOutcome.Delivered, "HeartbeatStopped", Start.AddMinutes(2)),
            Entry(Guid.NewGuid(), DeliveryOutcome.Delivered, "MessageFailed", Start.AddMinutes(3)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Outcomes(await List($"destination={destination}")), Has.Count.EqualTo(3));
            Assert.That(Outcomes(await List($"destination={destination}&outcome=Exhausted")), Is.EqualTo(new[] { "Exhausted" }));
            Assert.That(EventTypes(await List($"destination={destination}&eventType=HeartbeatStopped")), Is.EqualTo(new[] { "HeartbeatStopped" }));
            Assert.That(
                EventTypes(await List($"destination={destination}&from={Uri.EscapeDataString(Start.AddMinutes(1).ToString("O"))}&to={Uri.EscapeDataString(Start.AddMinutes(2).ToString("O"))}")),
                Is.EqualTo(new[] { "MessageFailed" }),
                "from is inclusive, to is exclusive");
        }
    }

    [Test]
    public async Task Pages_from_the_newest_delivery()
    {
        var destination = Guid.NewGuid();
        await Record([.. Enumerable.Range(0, 5).Select(i => Entry(destination, DeliveryOutcome.Delivered, "MessageFailed", Start.AddMinutes(i)))]);

        var first = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/deliveries?destination={destination}&limit=2", UriKind.Relative));
        var next = first.GetProperty("next").GetInt64();
        var second = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/deliveries?destination={destination}&limit=2&before={next}", UriKind.Relative));

        var ids = first.GetProperty("entries").EnumerateArray().Concat(second.GetProperty("entries").EnumerateArray()).Select(e => e.GetProperty("id").GetInt64()).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ids, Has.Count.EqualTo(4));
            Assert.That(ids, Is.Ordered.Descending);
            Assert.That(ids, Is.Unique);
        }
    }

    [TestCase("limit=0")]
    [TestCase("limit=501")]
    [TestCase("outcome=Lost")]
    [TestCase("from=2026-03-02T00:00:00Z&to=2026-03-01T00:00:00Z")]
    public async Task Rejects_invalid_filters(string query)
    {
        using var response = await host.Client.GetAsync(new Uri($"/api/deliveries?{query}", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    static DeliveryLogEntry Entry(Guid destination, DeliveryOutcome outcome, string eventType, DateTimeOffset recordedAt) => new()
    {
        NotificationId = Guid.NewGuid(),
        DestinationId = destination,
        EventType = eventType,
        Outcome = outcome,
        Attempt = 1,
        RecordedAt = recordedAt,
    };

    async Task Record(params DeliveryLogEntry[] entries) => await host.Use(async db =>
    {
        // One at a time, so the ids follow the order given
        foreach (var entry in entries)
        {
            db.DeliveryLog.Add(entry);
            await db.SaveChangesAsync();
        }

        return 0;
    });

    async Task<List<JsonElement>> List(string query)
    {
        var page = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/deliveries?{query}", UriKind.Relative));
        return [.. page.GetProperty("entries").EnumerateArray()];
    }

    static List<string?> Outcomes(List<JsonElement> entries) => [.. entries.Select(e => e.GetProperty("outcome").GetString())];

    static List<string?> EventTypes(List<JsonElement> entries) => [.. entries.Select(e => e.GetProperty("eventType").GetString())];
}
