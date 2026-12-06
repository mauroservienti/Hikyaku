using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class EventTypesTests
{
    [Test]
    public void Lists_every_event_the_factory_maps()
    {
        var mapped = typeof(NotificationFactory).GetMethods()
            .Where(method => method.Name == nameof(NotificationFactory.Create))
            .Select(method => method.GetParameters().Single().ParameterType.Name);

        Assert.That(EventTypes.All, Is.EquivalentTo(mapped));
    }
}
