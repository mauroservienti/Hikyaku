using NServiceBus.Transport;

namespace Hikyaku.Transports;

/// <summary>
/// Maps a ServiceControl <c>TransportType</c> value to a configured transport, see docs/design.md section 4.3.
/// </summary>
public static class TransportFactory
{
    public const string LearningTransport = "LearningTransport";

    /// <summary>
    /// ServiceControl transport types planned for v1 but not implemented yet.
    /// </summary>
    static readonly string[] Planned =
    [
        "RabbitMQ.QuorumConventionalRouting",
        "RabbitMQ.QuorumDirectRouting",
        "RabbitMQ.ClassicConventionalRouting",
        "RabbitMQ.ClassicDirectRouting",
        "NetStandardAzureServiceBus",
        "SQLServer",
    ];

    public static TransportDefinition Create(TransportOptions options, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.Equals(options.TransportType, LearningTransport, StringComparison.OrdinalIgnoreCase))
        {
            return LearningTransportFactory.Create(options, baseDirectory ?? AppContext.BaseDirectory);
        }

        if (Planned.Contains(options.TransportType, StringComparer.OrdinalIgnoreCase))
        {
            throw new TransportConfigurationException($"TransportType '{options.TransportType}' is not supported yet. Supported: {LearningTransport}.");
        }

        throw new TransportConfigurationException($"TransportType '{options.TransportType}' is unknown. Use the TransportType value of the ServiceControl Error instance.");
    }
}
