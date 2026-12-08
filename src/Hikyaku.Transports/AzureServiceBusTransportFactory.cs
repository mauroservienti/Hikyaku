using System.Data.Common;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using NServiceBus.Transport.AzureServiceBus;

namespace Hikyaku.Transports;

/// <summary>
/// Configures Azure Service Bus the way ServiceControl does, so Hikyaku subscribes on the topics ServiceControl
/// publishes to, see docs/design.md section 4.4.
/// </summary>
static class AzureServiceBusTransportFactory
{
    /// <summary>ServiceControl's own options.</summary>
    public const string TopicName = "TopicName";
    public const string EnablePartitioning = "EnablePartitioning";
    public const string HierarchyNamespace = "HierarchyNamespace";
    public const string TransportType = "TransportType";
    public const string Authentication = "Authentication";
    public const string ClientId = "ClientId";
    const string QueueLengthQueryDelayInterval = "QueueLengthQueryDelayInterval";
    const string ManagedIdentity = "Managed Identity";

    public static AzureServiceBusTransport Create(TransportOptions options)
    {
        var connectionString = options.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new TransportConfigurationException("Azure Service Bus needs a connection string (HIKYAKU_CONNECTIONSTRING): use the one of the ServiceControl Error instance, or the namespace's fully qualified name.");
        }

        connectionString = connectionString.Trim();

        // A bare namespace name signs in with DefaultAzureCredential, as in ServiceControl
        if (!connectionString.Contains('=', StringComparison.Ordinal))
        {
            if (connectionString.Contains("sb://", StringComparison.OrdinalIgnoreCase))
            {
                throw new TransportConfigurationException("When the Azure Service Bus connection string is a fully qualified namespace, it must not start with 'sb://'.");
            }

            if (connectionString.EndsWith('/'))
            {
                throw new TransportConfigurationException("When the Azure Service Bus connection string is a fully qualified namespace, it must not end with '/'.");
            }

            return Configure(new AzureServiceBusTransport(connectionString, new DefaultAzureCredential(), Topology(options, topicName: null)), useWebSockets: false, enablePartitioning: false, hierarchyNamespace: null);
        }

        var builder = Parse(connectionString);
        var topicName = Value(builder, TopicName);
        var hierarchyNamespace = Value(builder, HierarchyNamespace);
        var useWebSockets = Value(builder, TransportType) is { } transportType
            && Enum.TryParse<ServiceBusTransportType>(transportType, ignoreCase: true, out var parsed)
            && parsed == ServiceBusTransportType.AmqpWebSockets;
        var enablePartitioning = false;
        if (Value(builder, EnablePartitioning) is { } partitioning && !bool.TryParse(partitioning, out enablePartitioning))
        {
            throw new TransportConfigurationException($"EnablePartitioning in the Azure Service Bus connection string must be true or false, not '{partitioning}'.");
        }

        if (Value(builder, QueueLengthQueryDelayInterval) is { } interval && !int.TryParse(interval, out _))
        {
            throw new TransportConfigurationException($"QueueLengthQueryDelayInterval in the Azure Service Bus connection string must be a number of milliseconds, not '{interval}'.");
        }

        var endpoint = Value(builder, "Endpoint")
            ?? throw new TransportConfigurationException("The Azure Service Bus connection string needs an Endpoint.");
        var clientId = Value(builder, ClientId);
        var topology = Topology(options, topicName);

        AzureServiceBusTransport transport;
        if (string.Equals(Value(builder, Authentication), ManagedIdentity, StringComparison.Ordinal))
        {
            var fullyQualifiedNamespace = endpoint.TrimEnd('/').Replace("sb://", "", StringComparison.OrdinalIgnoreCase);
            var identity = clientId is null ? ManagedIdentityId.SystemAssigned : ManagedIdentityId.FromUserAssignedClientId(clientId);
            transport = new AzureServiceBusTransport(fullyQualifiedNamespace, new ManagedIdentityCredential(identity), topology);
        }
        else if (clientId is not null)
        {
            throw new TransportConfigurationException("ClientId is only allowed in the Azure Service Bus connection string with Authentication=Managed Identity.");
        }
        else
        {
            transport = new AzureServiceBusTransport(connectionString, topology);
        }

        return Configure(transport, useWebSockets, enablePartitioning, hierarchyNamespace);
    }

    static AzureServiceBusTransport Configure(AzureServiceBusTransport transport, bool useWebSockets, bool enablePartitioning, string? hierarchyNamespace)
    {
        transport.TransportTransactionMode = TransportTransactionMode.ReceiveOnly;
        transport.UseWebSockets = useWebSockets;
        transport.EnablePartitioning = enablePartitioning;
        if (!string.IsNullOrWhiteSpace(hierarchyNamespace))
        {
            transport.HierarchyNamespaceOptions = new HierarchyNamespaceOptions { HierarchyNamespace = hierarchyNamespace };
        }

        return transport;
    }

    /// <summary>
    /// ServiceControl's topology: one topic per event by default, a single topic when the connection string names one,
    /// or a custom mapping. With a single topic, ServiceControl publishes every event to it, so Hikyaku subscribes to
    /// all of its events there.
    /// </summary>
    static TopicTopology Topology(TransportOptions options, string? topicName)
    {
        if (topicName is not null)
        {
#pragma warning disable CS0618 // The migration topology is obsolete, but it's how ServiceControl publishes on a single topic
            return TopicTopology.FromOptions(new MigrationTopologyOptions
            {
                TopicToPublishTo = topicName,
                TopicToSubscribeOn = topicName,
                EventsToMigrateMap = [.. options.SubscribedEvents],
            });
#pragma warning restore CS0618
        }

        if (!string.IsNullOrWhiteSpace(options.AzureServiceBusTopology))
        {
            try
            {
                var topologyOptions = JsonSerializer.Deserialize(options.AzureServiceBusTopology, TopologyOptionsSerializationContext.Default.TopologyOptions)
                    ?? throw new JsonException("The topology is empty.");
                return TopicTopology.FromOptions(topologyOptions);
            }
            catch (JsonException exception)
            {
                throw new TransportConfigurationException($"The Azure Service Bus topology (HIKYAKU_TRANSPORT_ASBS_TOPOLOGY) isn't valid JSON: {exception.Message}");
            }
        }

        return TopicTopology.Default;
    }

    static DbConnectionStringBuilder Parse(string connectionString)
    {
        try
        {
            return new DbConnectionStringBuilder { ConnectionString = connectionString };
        }
        catch (ArgumentException exception)
        {
            throw new TransportConfigurationException($"The Azure Service Bus connection string isn't valid: {exception.Message}");
        }
    }

    static string? Value(DbConnectionStringBuilder builder, string name) =>
        builder.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value?.ToString()) ? value.ToString() : null;
}
