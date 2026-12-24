using System.Text.Json;
using Hikyaku.Delivery.Payload;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests.Payload;

public class PayloadRendererTests
{
    static readonly Notification Failure = new()
    {
        NotificationId = Guid.Parse("0b7e2c1a-0000-4000-8000-000000000001"),
        EventType = "MessageFailed",
        Severity = Severity.Error,
        OccurredAt = new DateTimeOffset(2026, 12, 3, 9, 41, 12, TimeSpan.Zero),
        EndpointName = "Sales.Endpoint",
        Host = "sales-01",
        MessageType = "Sales.PlaceOrder",
        FailedMessageId = "8b9c",
        ExceptionType = "System.TimeoutException",
        ExceptionMessage = "Order 1234 timed out",
    };

    [Test]
    public void Renders_the_documented_fields()
    {
        var payload = Parse(PayloadRenderer.Render(Failure, new PayloadOptions(IncludeExceptionText: false, new Uri("https://servicepulse.example.com"))));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.GetProperty("schemaVersion").GetInt32(), Is.EqualTo(1));
            Assert.That(payload.GetProperty("notificationId").GetString(), Is.EqualTo("0b7e2c1a-0000-4000-8000-000000000001"));
            Assert.That(payload.GetProperty("eventType").GetString(), Is.EqualTo("MessageFailed"));
            Assert.That(payload.GetProperty("severity").GetString(), Is.EqualTo("error"));
            Assert.That(payload.GetProperty("occurredAt").GetString(), Is.EqualTo("2026-12-03T09:41:12Z"));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo("Sales.PlaceOrder failed in Sales.Endpoint"));
            Assert.That(payload.GetProperty("endpointName").GetString(), Is.EqualTo("Sales.Endpoint"));
            Assert.That(payload.GetProperty("host").GetString(), Is.EqualTo("sales-01"));
            Assert.That(payload.GetProperty("messageType").GetString(), Is.EqualTo("Sales.PlaceOrder"));
            Assert.That(payload.GetProperty("failedMessageId").GetString(), Is.EqualTo("8b9c"));
            Assert.That(payload.GetProperty("exceptionType").GetString(), Is.EqualTo("System.TimeoutException"));
            Assert.That(payload.GetProperty("servicePulseUrl").GetString(), Is.EqualTo("https://servicepulse.example.com/#/messages/8b9c"));
            Assert.That(payload.GetProperty("source").GetString(), Is.EqualTo("hikyaku"));
        }
    }

    [Test]
    public void Names_the_ServiceControl_instance_that_stopped_answering()
    {
        var unreachable = NotificationFactory.ServiceControlUnreachable(new Uri("https://servicecontrol.example.com:33333"), new DateTimeOffset(2026, 12, 3, 9, 41, 12, TimeSpan.Zero));
        var payload = Parse(PayloadRenderer.Render(unreachable, new PayloadOptions(IncludeExceptionText: false, new Uri("https://servicepulse.example.com"))));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.GetProperty("eventType").GetString(), Is.EqualTo("ServiceControlUnreachable"));
            Assert.That(payload.GetProperty("severity").GetString(), Is.EqualTo("error"));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo("ServiceControl isn't answering"));
            Assert.That(payload.GetProperty("serviceControlUrl").GetString(), Is.EqualTo("https://servicecontrol.example.com:33333/"));
            Assert.That(payload.TryGetProperty("endpointName", out _), Is.False);
            // ServicePulse depends on the ServiceControl that's down
            Assert.That(payload.TryGetProperty("servicePulseUrl", out _), Is.False);
            Assert.That(Parse(PayloadRenderer.Render(Failure, new PayloadOptions(false, null))).TryGetProperty("serviceControlUrl", out _), Is.False);
        }
    }

    [Test]
    public void Marks_test_notifications()
    {
        var options = new PayloadOptions(IncludeExceptionText: false, ServicePulseUrl: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Parse(PayloadRenderer.Render(Failure with { Test = true }, options)).GetProperty("test").GetBoolean(), Is.True);
            Assert.That(Parse(PayloadRenderer.Render(Failure, options)).TryGetProperty("test", out _), Is.False);
        }
    }

    [Test]
    public void Leaves_exception_text_out_unless_the_destination_opts_in()
    {
        var without = Parse(PayloadRenderer.Render(Failure, new PayloadOptions(IncludeExceptionText: false, null)));
        var with = Parse(PayloadRenderer.Render(Failure, new PayloadOptions(IncludeExceptionText: true, null)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(without.TryGetProperty("exceptionMessage", out _), Is.False);
            Assert.That(with.GetProperty("exceptionMessage").GetString(), Is.EqualTo("Order 1234 timed out"));
        }
    }

    [Test]
    public void Leaves_out_fields_that_do_not_apply()
    {
        var archived = new Notification { EventType = "FailedMessagesArchived", Severity = Severity.Info, MessageCount = 3 };

        var payload = Parse(PayloadRenderer.Render(archived, new PayloadOptions(IncludeExceptionText: true, null)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.TryGetProperty("endpointName", out _), Is.False);
            Assert.That(payload.TryGetProperty("servicePulseUrl", out _), Is.False);
            Assert.That(payload.GetProperty("messageCount").GetInt32(), Is.EqualTo(3));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo("3 failed messages archived"));
        }
    }

    [TestCase("Sales.PlaceOrder", "Sales.Endpoint", "Failed Sales.PlaceOrder in Sales.Endpoint was resolved by a retry")]
    [TestCase(null, "Sales.Endpoint", "Failed message 8b9c in Sales.Endpoint was resolved by a retry")]
    [TestCase(null, null, "Failed message 8b9c was resolved by a retry")]
    public void Names_where_a_resolved_message_failed_when_it_is_known(string? messageType, string? endpointName, string title)
    {
        var resolved = new Notification
        {
            EventType = "MessageFailureResolvedByRetry",
            Severity = Severity.Resolved,
            FailedMessageId = "8b9c",
            MessageType = messageType,
            EndpointName = endpointName,
        };

        var payload = Parse(PayloadRenderer.Render(resolved, new PayloadOptions(IncludeExceptionText: false, null)));

        Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo(title));
    }

    [Test]
    public void Names_the_endpoint_of_archived_messages_when_it_is_known()
    {
        var archived = new Notification { EventType = "FailedMessagesArchived", Severity = Severity.Info, MessageCount = 1, EndpointName = "Sales" };

        var payload = Parse(PayloadRenderer.Render(archived, new PayloadOptions(IncludeExceptionText: false, null)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.GetProperty("endpointName").GetString(), Is.EqualTo("Sales"));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo("1 failed message from Sales archived"));
        }
    }

    [Test]
    public void Reports_the_deliveries_the_rate_limit_suppressed_before_this_one()
    {
        var options = new PayloadOptions(IncludeExceptionText: false, null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Parse(PayloadRenderer.Render(Failure with { SuppressedCount = 4 }, options)).GetProperty("suppressedCount").GetInt32(), Is.EqualTo(4));
            Assert.That(Parse(PayloadRenderer.Render(Failure, options)).TryGetProperty("suppressedCount", out _), Is.False);
        }
    }

    static JsonElement Parse(byte[] json) => JsonDocument.Parse(json).RootElement;
}
