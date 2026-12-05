using Hikyaku.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using NServiceBus.Testing;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.Tests.Messaging;

public class ServiceControlEventHandlerTests
{
    [Test]
    public async Task Handles_every_event_without_sending_anything()
    {
        var handler = new ServiceControlEventHandler(NullLogger<ServiceControlEventHandler>.Instance);
        var context = new TestableMessageHandlerContext();

        await handler.Handle(new MessageFailed { FailedMessageId = "1" }, context);
        await handler.Handle(new HeartbeatStopped { EndpointName = "Sales", Host = "sales-01" }, context);
        await handler.Handle(new FailedMessagesArchived { FailedMessagesIds = ["1", "2"] }, context);

        Assert.That(context.SentMessages, Is.Empty);
    }
}
