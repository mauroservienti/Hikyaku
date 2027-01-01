using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class EventTypesTests
{
    [Test]
    public void Subscribes_to_every_ServiceControl_event_the_factory_maps()
    {
        var mapped = typeof(NotificationFactory).GetMethods()
            .Where(method => method.Name == nameof(NotificationFactory.Create))
            .Select(method => method.GetParameters().Single().ParameterType.Name);

        Assert.That(EventTypes.ServiceControl, Is.EquivalentTo(mapped));
    }

    [Test]
    public void Lets_rules_select_Hikyakus_own_events_too()
    {
        Assert.That(EventTypes.All, Is.EquivalentTo(EventTypes.ServiceControl.Append(EventTypes.ServiceControlUnreachable).Append(EventTypes.ServiceControlRestored)));
    }
}
