using Hikyaku.Delivery.Payload;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests.Payload;

public class ServicePulseLinksTests
{
    static readonly Uri ServicePulse = new("https://servicepulse.example.com/");

    [TestCase("MessageFailed", "https://servicepulse.example.com/#/messages/f%201")]
    [TestCase("MessageFailureResolvedByRetry", "https://servicepulse.example.com/#/messages/f%201")]
    [TestCase("MessageFailureResolvedManually", "https://servicepulse.example.com/#/messages/f%201")]
    [TestCase("MessageEditedAndRetried", "https://servicepulse.example.com/#/messages/f%201")]
    [TestCase("HeartbeatStopped", "https://servicepulse.example.com/#/heartbeats/instances/Sales%20Orders")]
    [TestCase("HeartbeatRestored", "https://servicepulse.example.com/#/heartbeats/instances/Sales%20Orders")]
    [TestCase("CustomCheckFailed", "https://servicepulse.example.com/#/custom-checks")]
    [TestCase("CustomCheckSucceeded", "https://servicepulse.example.com/#/custom-checks")]
    [TestCase("FailedMessagesArchived", "https://servicepulse.example.com/#/failed-messages/all-deleted-messages")]
    [TestCase("FailedMessagesUnArchived", "https://servicepulse.example.com/#/failed-messages/all-failed-messages")]
    public void Links_each_event_to_its_page(string eventType, string expected)
    {
        var notification = new Notification { EventType = eventType, FailedMessageId = "f 1", EndpointName = "Sales Orders" };

        Assert.That(ServicePulseLinks.For(notification, ServicePulse)?.AbsoluteUri, Is.EqualTo(expected));
    }

    [Test]
    public void Has_no_link_without_a_ServicePulse_url() =>
        Assert.That(ServicePulseLinks.For(new Notification { EventType = "MessageFailed", FailedMessageId = "1" }, null), Is.Null);

    [Test]
    public void Keeps_a_path_prefix() =>
        Assert.That(
            ServicePulseLinks.For(new Notification { EventType = "CustomCheckFailed" }, new Uri("https://example.com/servicepulse"))?.AbsoluteUri,
            Is.EqualTo("https://example.com/servicepulse/#/custom-checks"));
}
