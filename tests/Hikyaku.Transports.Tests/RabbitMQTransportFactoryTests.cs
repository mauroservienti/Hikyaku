using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

/// <summary>ServiceControl's RabbitMQ names and options, see docs/design.md section 4.4.</summary>
public class RabbitMQTransportFactoryTests
{
    const string ConnectionString = "host=rabbit;username=hikyaku;password=secret";

    [TestCase("RabbitMQ.QuorumConventionalRouting")]
    [TestCase("RabbitMQ.QuorumDirectRouting")]
    [TestCase("RabbitMQ.ClassicConventionalRouting")]
    [TestCase("RabbitMQ.ClassicDirectRouting")]
    [TestCase("rabbitmq.quorumconventionalrouting")]
    public void Creates_RabbitMQ_for_each_ServiceControl_name(string transportType)
    {
        var transport = Create(transportType, ConnectionString);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.TransportTransactionMode, Is.EqualTo(TransportTransactionMode.ReceiveOnly));
            Assert.That(transport.ValidateDeliveryLimits, Is.True);
            Assert.That(transport.ValidateRemoteCertificate, Is.True);
            Assert.That(transport.ManagementApiConfiguration, Is.Null, "inferred from the connection, as in ServiceControl");
        }
    }

    [TestCase("ServiceControl.Transports.RabbitMQ.QuorumConventialRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ", "RabbitMQ.QuorumConventionalRouting")]
    [TestCase("RabbitMQ.ConventionalRouting", "RabbitMQ.ClassicConventionalRouting")]
    [TestCase("NServiceBus.RabbitMQTransport, NServiceBus.Transports.RabbitMQ", "RabbitMQ.ClassicConventionalRouting")]
    [TestCase("RabbitMQ.DirectRouting", "RabbitMQ.ClassicDirectRouting")]
    public void Accepts_ServiceControls_aliases_and_retired_names(string transportType, string name)
    {
        Assert.That(TransportFactory.Name(transportType), Is.EqualTo(name));
    }

    [Test]
    public void Applies_ServiceControls_connection_string_options()
    {
        var transport = Create("RabbitMQ.QuorumConventionalRouting",
            ConnectionString + ";ValidateDeliveryLimits=false;DisableRemoteCertificateValidation=true;UseExternalAuthMechanism=true;ManagementApiUrl=https://rabbit:15671;ManagementApiUserName=admin;ManagementApiPassword=admin-secret");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.ValidateDeliveryLimits, Is.False);
            Assert.That(transport.ValidateRemoteCertificate, Is.False);
            Assert.That(transport.AuthMechanisms.Single(), Is.TypeOf<RabbitMQ.Client.ExternalMechanismFactory>());
            Assert.That(transport.ManagementApiConfiguration!.Url, Is.EqualTo("https://rabbit:15671"));
            Assert.That(transport.ManagementApiConfiguration.UserName, Is.EqualTo("admin"));
            Assert.That(transport.ManagementApiConfiguration.Password, Is.EqualTo("admin-secret"));
        }
    }

    [Test]
    public void Reads_no_options_from_an_AMQP_URI()
    {
        var transport = Create("RabbitMQ.QuorumConventionalRouting", "amqps://hikyaku:secret@rabbit:5671/");

        Assert.That(transport.ValidateDeliveryLimits, Is.True);
    }

    [Test]
    public void Warns_when_the_broker_certificate_isnt_checked()
    {
        var warnings = TransportFactory.Warnings(new TransportOptions("RabbitMQ.QuorumConventionalRouting", ConnectionString + ";DisableRemoteCertificateValidation=true", false));

        Assert.That(warnings.Single(), Does.Contain("DisableRemoteCertificateValidation"));
    }

    [Test]
    public void Has_no_warnings_for_a_plain_connection_string()
    {
        Assert.That(TransportFactory.Warnings(new TransportOptions("RabbitMQ.QuorumConventionalRouting", ConnectionString, false)), Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    public void Requires_a_connection_string(string? connectionString)
    {
        var exception = Assert.Throws<TransportConfigurationException>(() => Create("RabbitMQ.QuorumConventionalRouting", connectionString));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_CONNECTIONSTRING"));
    }

    [Test]
    public void Requires_both_management_credentials()
    {
        var exception = Assert.Throws<TransportConfigurationException>(() => Create("RabbitMQ.QuorumConventionalRouting", ConnectionString + ";ManagementApiUserName=admin"));

        Assert.That(exception.Message, Does.Contain("ManagementApiPassword"));
    }

    static RabbitMQTransport Create(string transportType, string? connectionString) =>
        (RabbitMQTransport)TransportFactory.Create(new TransportOptions(transportType, connectionString, IncludeLearningTransport: false));
}
