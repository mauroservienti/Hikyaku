using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

public class TransportFactoryTests
{
    [TestCase("LearningTransport")]
    [TestCase("learningtransport")]
    public void Creates_the_learning_transport_when_opted_in(string transportType)
    {
        var transport = TransportFactory.Create(new TransportOptions(transportType, "/tmp/lt", IncludeLearningTransport: true));

        Assert.That(transport, Is.TypeOf<LearningTransport>());
        var learning = (LearningTransport)transport;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(learning.StorageDirectory, Is.EqualTo("/tmp/lt"));
            Assert.That(learning.RestrictPayloadSize, Is.False);
            Assert.That(learning.TransportTransactionMode, Is.EqualTo(TransportTransactionMode.ReceiveOnly));
        }
    }

    [Test]
    public void Refuses_the_learning_transport_without_opt_in()
    {
        var exception = Assert.Throws<TransportConfigurationException>(() =>
            TransportFactory.Create(new TransportOptions("LearningTransport", "/tmp/lt", IncludeLearningTransport: false)));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_INCLUDELEARNINGTRANSPORT"));
    }

    [Test]
    public void Warns_about_the_learning_transport()
    {
        var warnings = TransportFactory.Warnings(new TransportOptions("LearningTransport", "/tmp/lt", IncludeLearningTransport: true));

        Assert.That(warnings.Single(), Does.Contain("development only"));
    }

    [Test]
    public void Reports_planned_transports_as_not_supported_yet()
    {
        var exception = Assert.Throws<TransportConfigurationException>(() =>
            TransportFactory.Create(new TransportOptions("NetStandardAzureServiceBus", "Endpoint=sb://hikyaku.servicebus.windows.net/", false)));

        Assert.That(exception.Message, Does.Contain("not supported yet"));
    }

    [Test]
    public void Reports_unknown_transports()
    {
        var exception = Assert.Throws<TransportConfigurationException>(() =>
            TransportFactory.Create(new TransportOptions("Carrier.Pigeon", null, false)));

        Assert.That(exception.Message, Does.Contain("unknown"));
    }
}
