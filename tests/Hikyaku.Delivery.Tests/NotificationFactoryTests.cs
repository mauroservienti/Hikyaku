using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.Delivery.Tests;

public class NotificationFactoryTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    static readonly DateTime FailedAt = new(2026, 12, 5, 9, 41, 12, DateTimeKind.Unspecified);
    static readonly Guid HostId = Guid.NewGuid();

    readonly NotificationFactory factory = new(new FakeTimeProvider(Now));

    [Test]
    public void Makes_a_sample_marked_as_a_test()
    {
        var sample = factory.Sample();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sample.Test, Is.True);
            Assert.That(sample.EventType, Is.EqualTo(nameof(MessageFailed)));
            Assert.That(sample.OccurredAt, Is.EqualTo(Now));
            Assert.That(sample.NotificationId, Is.Not.EqualTo(Guid.Empty));
        }
    }

    [Test]
    public void Maps_MessageFailed()
    {
        var notification = factory.Create(new MessageFailed
        {
            FailedMessageId = "f-1",
            MessageType = "Sales.PlaceOrder",
            ProcessingEndpoint = new MessageFailed.Endpoint { Name = "Sales", Host = "sales-01", HostId = HostId },
            FailureDetails = new MessageFailed.FailureInfo
            {
                TimeOfFailure = FailedAt,
                Exception = new MessageFailed.FailureInfo.ExceptionInfo { ExceptionType = "System.TimeoutException", Message = "Timed out" },
            },
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(notification.NotificationId, Is.Not.EqualTo(Guid.Empty));
            Assert.That(notification.EventType, Is.EqualTo("MessageFailed"));
            Assert.That(notification.Severity, Is.EqualTo(Severity.Error));
            Assert.That(notification.OccurredAt, Is.EqualTo(new DateTimeOffset(FailedAt, TimeSpan.Zero)));
            Assert.That(notification.EndpointName, Is.EqualTo("Sales"));
            Assert.That(notification.Host, Is.EqualTo("sales-01"));
            Assert.That(notification.HostId, Is.EqualTo(HostId));
            Assert.That(notification.MessageType, Is.EqualTo("Sales.PlaceOrder"));
            Assert.That(notification.FailedMessageId, Is.EqualTo("f-1"));
            Assert.That(notification.ExceptionType, Is.EqualTo("System.TimeoutException"));
            Assert.That(notification.ExceptionMessage, Is.EqualTo("Timed out"));
        }
    }

    [Test]
    public void Maps_heartbeat_events_with_their_own_timestamps()
    {
        var stopped = factory.Create(new HeartbeatStopped { EndpointName = "Sales", Host = "sales-01", HostId = HostId, DetectedAt = FailedAt });
        var restored = factory.Create(new HeartbeatRestored { EndpointName = "Sales", Host = "sales-01", HostId = HostId, RestoredAt = FailedAt });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stopped.Severity, Is.EqualTo(Severity.Error));
            Assert.That(restored.Severity, Is.EqualTo(Severity.Resolved));
            Assert.That(stopped.OccurredAt, Is.EqualTo(new DateTimeOffset(FailedAt, TimeSpan.Zero)));
            Assert.That(restored.EndpointName, Is.EqualTo("Sales"));
        }
    }

    [Test]
    public void Maps_custom_check_events()
    {
        var failed = factory.Create(new CustomCheckFailed { CustomCheckId = "Gateway", Category = "Connectivity", FailureReason = "Down", EndpointName = "Billing", FailedAt = FailedAt });
        var succeeded = factory.Create(new CustomCheckSucceeded { CustomCheckId = "Gateway", Category = "Connectivity", EndpointName = "Billing", SucceededAt = FailedAt });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failed.Severity, Is.EqualTo(Severity.Warning));
            Assert.That(failed.CustomCheckId, Is.EqualTo("Gateway"));
            Assert.That(failed.FailureReason, Is.EqualTo("Down"));
            Assert.That(succeeded.Severity, Is.EqualTo(Severity.Resolved));
            Assert.That(succeeded.FailureReason, Is.Null);
        }
    }

    [Test]
    public void Uses_the_receive_time_for_events_without_a_timestamp()
    {
        var archived = factory.Create(new FailedMessagesArchived { FailedMessagesIds = ["a", "b"] });
        var resolved = factory.Create(new MessageFailureResolvedByRetry { FailedMessageId = "f-1" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(archived.OccurredAt, Is.EqualTo(Now));
            Assert.That(archived.MessageCount, Is.EqualTo(2));
            Assert.That(archived.Severity, Is.EqualTo(Severity.Info));
            Assert.That(resolved.OccurredAt, Is.EqualTo(Now));
            Assert.That(resolved.FailedMessageId, Is.EqualTo("f-1"));
            Assert.That(resolved.Severity, Is.EqualTo(Severity.Resolved));
        }
    }

    [Test]
    public void Makes_ServiceControl_unreachable_and_restored()
    {
        var url = new Uri("https://servicecontrol.example.com:33333/");
        var since = Now.AddMinutes(-5);
        var unreachable = NotificationFactory.ServiceControlUnreachable(url, since);
        var restored = NotificationFactory.ServiceControlRestored(url, Now);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unreachable.EventType, Is.EqualTo("ServiceControlUnreachable"));
            Assert.That(unreachable.Severity, Is.EqualTo(Severity.Error));
            Assert.That(unreachable.OccurredAt, Is.EqualTo(since));
            Assert.That(unreachable.ServiceControlUrl, Is.EqualTo(url));
            Assert.That(unreachable.EndpointName, Is.Null);
            Assert.That(restored.EventType, Is.EqualTo("ServiceControlRestored"));
            Assert.That(restored.Severity, Is.EqualTo(Severity.Resolved));
            Assert.That(restored.OccurredAt, Is.EqualTo(Now));
            Assert.That(restored.ServiceControlUrl, Is.EqualTo(url));
            Assert.That(restored.NotificationId, Is.Not.EqualTo(unreachable.NotificationId));
        }
    }

    [Test]
    public void Gives_each_notification_its_own_id()
    {
        var first = factory.Create(new MessageEditedAndRetried());
        var second = factory.Create(new MessageEditedAndRetried());

        Assert.That(first.NotificationId, Is.Not.EqualTo(second.NotificationId));
    }
}
