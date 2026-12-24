using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Transports;

namespace Hikyaku.Messaging;

static class HikyakuTransport
{
    /// <summary>The transport settings, with the ServiceControl events Hikyaku subscribes to.</summary>
    public static TransportOptions TransportOptions(this HikyakuSettings settings) =>
        new(settings.TransportType, settings.ConnectionString, settings.IncludeLearningTransport)
        {
            SubscribedEvents = [.. EventTypes.ServiceControl.Select(name => $"{HikyakuEndpointConfiguration.ContractsNamespace}.{name}")],
            AzureServiceBusTopology = settings.Transport.ASBS.Topology,
        };
}
