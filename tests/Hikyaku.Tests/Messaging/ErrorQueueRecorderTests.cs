using System.Text.Json;
using Hikyaku.Delivery;
using Hikyaku.Messaging;
using Hikyaku.Storage.Entities;
using NServiceBus;
using NServiceBus.Faults;
using NUnit.Framework;

namespace Hikyaku.Tests.Messaging;

public class ErrorQueueRecorderTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Describes_an_exhausted_delivery()
    {
        var delivery = new ForwardNotification
        {
            DestinationId = Guid.NewGuid(),
            Notification = new Notification { NotificationId = Guid.NewGuid(), EventType = "MessageFailed" },
        };
        var headers = new Dictionary<string, string>
        {
            [Headers.EnclosedMessageTypes] = $"{typeof(ForwardNotification).AssemblyQualifiedName}",
            [Headers.DelayedRetries] = "5",
        };
        var failed = new FailedMessage("m1", headers, JsonSerializer.SerializeToUtf8Bytes(delivery), new DeliveryRetryException("Destination answered 503", 503, null), "hikyaku.error");

        var (entry, exhausted) = ErrorQueueRecorder.Describe(failed, Now);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.Kind, Is.EqualTo(ErrorQueueEntryKind.Delivery));
            Assert.That(entry.MessageType, Is.EqualTo("Hikyaku.Messaging.ForwardNotification"));
            Assert.That(entry.DestinationId, Is.EqualTo(delivery.DestinationId));
            Assert.That(entry.NotificationId, Is.EqualTo(delivery.Notification.NotificationId));
            Assert.That(entry.EventType, Is.EqualTo("MessageFailed"));
            Assert.That(exhausted!.Outcome, Is.EqualTo(DeliveryOutcome.Exhausted));
            Assert.That(exhausted.Attempt, Is.EqualTo(6));
            Assert.That(exhausted.HttpStatus, Is.EqualTo(503));
        }
    }

    [Test]
    public void Describes_a_failed_event_with_its_subject()
    {
        var headers = new Dictionary<string, string> { [Headers.EnclosedMessageTypes] = "ServiceControl.Contracts.MessageFailed, ServiceControl.Contracts" };
        var failed = new FailedMessage("m2", headers, """{"FailedMessageId":"abc","ProcessingEndpoint":{"Name":"Sales"}}"""u8.ToArray(), new TimeoutException("db down"), "hikyaku.error");

        var (entry, exhausted) = ErrorQueueRecorder.Describe(failed, Now);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.Kind, Is.EqualTo(ErrorQueueEntryKind.Event));
            Assert.That(entry.EventType, Is.EqualTo("MessageFailed"));
            Assert.That(entry.Subject, Is.EqualTo("abc"));
            Assert.That(entry.ExceptionType, Is.EqualTo("System.TimeoutException"));
            Assert.That(exhausted, Is.Null);
        }
    }

    [Test]
    public void Redacts_urls_from_exception_messages()
    {
        var headers = new Dictionary<string, string> { [Headers.EnclosedMessageTypes] = "ServiceControl.Contracts.HeartbeatStopped" };
        var failed = new FailedMessage("m3", headers, """{"EndpointName":"Sales"}"""u8.ToArray(), new InvalidOperationException("POST https://example.com/secret failed"), "hikyaku.error");

        var (entry, _) = ErrorQueueRecorder.Describe(failed, Now);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.Subject, Is.EqualTo("Sales"));
            Assert.That(entry.ExceptionMessage, Is.EqualTo("POST [redacted URL] failed"));
        }
    }
}
