using Hikyaku.Messaging;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.Tests.Messaging;

public class HikyakuEndpointConfigurationTests
{
    [TestCase(typeof(MessageFailed))]
    [TestCase(typeof(HeartbeatStopped))]
    [TestCase(typeof(CustomCheckFailed))]
    [TestCase(typeof(FailedMessagesArchived))]
    [TestCase(typeof(MessageEditedAndRetried))]
    public void Treats_ServiceControl_contracts_as_events(Type type) =>
        Assert.That(HikyakuEndpointConfiguration.IsEvent(type), Is.True);

    [Test]
    public void Does_not_treat_other_types_as_events() =>
        Assert.That(HikyakuEndpointConfiguration.IsEvent(typeof(string)), Is.False);
}
