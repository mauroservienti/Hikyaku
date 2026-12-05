using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

public class ErrorQueueGuardTests
{
    [Test]
    public void Accepts_a_dedicated_queue() =>
        Assert.DoesNotThrow(() => ErrorQueueGuard.Validate("hikyaku.error", "Hikyaku", ["error"]));

    [TestCase("error")]
    [TestCase("Error")]
    public void Refuses_a_ServiceControl_error_queue(string errorQueue)
    {
        var exception = Assert.Throws<TransportConfigurationException>(() => ErrorQueueGuard.Validate(errorQueue, "Hikyaku", ["error", "error.log"]));

        Assert.That(exception.Message, Does.Contain("loop"));
    }

    [Test]
    public void Refuses_the_input_queue() =>
        Assert.Throws<TransportConfigurationException>(() => ErrorQueueGuard.Validate("hikyaku", "Hikyaku", ["error"]));
}
