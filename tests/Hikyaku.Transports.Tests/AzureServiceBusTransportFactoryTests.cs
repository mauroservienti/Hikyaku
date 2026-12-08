using NServiceBus.Transport.AzureServiceBus;
using NUnit.Framework;

namespace Hikyaku.Transports.Tests;

/// <summary>ServiceControl's Azure Service Bus name, options and topologies, see docs/design.md section 4.4.</summary>
public class AzureServiceBusTransportFactoryTests
{
    const string ConnectionString = "Endpoint=sb://hikyaku.servicebus.windows.net/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=c2VjcmV0";
    const string MessageFailed = "ServiceControl.Contracts.MessageFailed";

    [TestCase("NetStandardAzureServiceBus")]
    [TestCase("ServiceControl.Transports.AzureServiceBus.AzureServiceBusTransport, ServiceControl.Transports.AzureServiceBus")]
    public void Creates_Azure_Service_Bus_with_one_topic_per_event_by_default(string transportType)
    {
        var transport = Create(new TransportOptions(transportType, ConnectionString, false));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.TransportTransactionMode, Is.EqualTo(TransportTransactionMode.ReceiveOnly));
            Assert.That(transport.Topology, Is.TypeOf<TopicPerEventTopology>());
            Assert.That(transport.UseWebSockets, Is.False);
            Assert.That(transport.EnablePartitioning, Is.False);
        }
    }

    [Test]
    public void Applies_ServiceControls_connection_string_options()
    {
        var transport = Create(new TransportOptions("NetStandardAzureServiceBus", ConnectionString + ";TransportType=AmqpWebSockets;EnablePartitioning=true;HierarchyNamespace=ops;QueueLengthQueryDelayInterval=500", false));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.UseWebSockets, Is.True);
            Assert.That(transport.EnablePartitioning, Is.True);
            Assert.That(transport.HierarchyNamespaceOptions.HierarchyNamespace, Is.EqualTo("ops"));
        }
    }

    [Test]
    public void Subscribes_on_ServiceControls_single_topic()
    {
        var transport = Create(new TransportOptions("NetStandardAzureServiceBus", ConnectionString + ";TopicName=bundle-1", false) { SubscribedEvents = [MessageFailed] });

#pragma warning disable CS0618 // The migration topology is how ServiceControl publishes on a single topic
        var topology = (MigrationTopology)transport.Topology;
        var options = (MigrationTopologyOptions)Options(topology);
#pragma warning restore CS0618
        using (Assert.EnterMultipleScope())
        {
            Assert.That(topology.TopicToSubscribeOn, Is.EqualTo("bundle-1"));
            Assert.That(topology.TopicToPublishTo, Is.EqualTo("bundle-1"));
            Assert.That(options.EventsToMigrateMap, Is.EquivalentTo(new[] { MessageFailed }));
        }
    }

    [Test]
    public void Reads_ServiceControls_custom_topology()
    {
        const string Json = """{ "SubscribedEventToTopicsMap": { "ServiceControl.Contracts.MessageFailed": [ "failures" ] } }""";

        var transport = Create(new TransportOptions("NetStandardAzureServiceBus", ConnectionString, false) { AzureServiceBusTopology = Json });

        var options = Options((TopicPerEventTopology)transport.Topology);
        Assert.That(options.SubscribedEventToTopicsMap[MessageFailed].Select(entry => entry.Topic), Is.EquivalentTo(new[] { "failures" }));
    }

    [Test]
    public void Refuses_a_custom_topology_that_isnt_JSON()
    {
        var exception = Assert.Throws<TransportConfigurationException>(() =>
            Create(new TransportOptions("NetStandardAzureServiceBus", ConnectionString, false) { AzureServiceBusTopology = "{ not json" }));

        Assert.That(exception.Message, Does.Contain("HIKYAKU_TRANSPORT_ASBS_TOPOLOGY"));
    }

    [TestCase("hikyaku.servicebus.windows.net")]
    [TestCase("Endpoint=sb://hikyaku.servicebus.windows.net/;Authentication=Managed Identity")]
    [TestCase("Endpoint=sb://hikyaku.servicebus.windows.net/;Authentication=Managed Identity;ClientId=00000000-0000-0000-0000-000000000001")]
    public void Signs_in_with_an_Azure_identity(string connectionString)
    {
        Assert.That(() => Create(new TransportOptions("NetStandardAzureServiceBus", connectionString, false)), Throws.Nothing);
    }

    [TestCase("sb://hikyaku.servicebus.windows.net", "sb://")]
    [TestCase("hikyaku.servicebus.windows.net/", "'/'")]
    [TestCase(ConnectionString + ";ClientId=1", "Managed Identity")]
    [TestCase(ConnectionString + ";EnablePartitioning=sometimes", "EnablePartitioning")]
    [TestCase("SharedAccessKeyName=x;SharedAccessKey=y", "Endpoint")]
    public void Refuses_connection_strings_ServiceControl_refuses(string connectionString, string message)
    {
        var exception = Assert.Throws<TransportConfigurationException>(() => Create(new TransportOptions("NetStandardAzureServiceBus", connectionString, false)));

        Assert.That(exception.Message, Does.Contain(message));
    }

    // The transport doesn't expose the options it was created from
    static TopologyOptions Options(TopicTopology topology) =>
        (TopologyOptions)typeof(TopicTopology).GetProperty("Options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(topology)!;

    static AzureServiceBusTransport Create(TransportOptions options) => (AzureServiceBusTransport)TransportFactory.Create(options);
}
