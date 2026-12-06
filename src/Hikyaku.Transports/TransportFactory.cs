using NServiceBus.Transport;

namespace Hikyaku.Transports;

/// <summary>
/// Maps a ServiceControl <c>TransportType</c> value to a configured transport, see docs/design.md section 4.3. The
/// names, aliases and retired names are ServiceControl's, from its <c>transport.manifest</c> files.
/// </summary>
public static class TransportFactory
{
    public const string LearningTransport = "LearningTransport";
    public const string RabbitMQQuorumConventionalRouting = "RabbitMQ.QuorumConventionalRouting";
    public const string RabbitMQQuorumDirectRouting = "RabbitMQ.QuorumDirectRouting";
    public const string RabbitMQClassicConventionalRouting = "RabbitMQ.ClassicConventionalRouting";
    public const string RabbitMQClassicDirectRouting = "RabbitMQ.ClassicDirectRouting";
    public const string SQLServer = "SQLServer";

    delegate TransportDefinition Factory(TransportOptions options, string baseDirectory);

    static readonly Dictionary<string, Factory> Factories = new(StringComparer.OrdinalIgnoreCase)
    {
        [LearningTransport] = LearningTransportFactory.Create,
        [RabbitMQQuorumConventionalRouting] = (options, _) => RabbitMQTransportFactory.Create(options.ConnectionString, QueueType.Quorum, conventionalRouting: true),
        [RabbitMQQuorumDirectRouting] = (options, _) => RabbitMQTransportFactory.Create(options.ConnectionString, QueueType.Quorum, conventionalRouting: false),
        [RabbitMQClassicConventionalRouting] = (options, _) => RabbitMQTransportFactory.Create(options.ConnectionString, QueueType.Classic, conventionalRouting: true),
        [RabbitMQClassicDirectRouting] = (options, _) => RabbitMQTransportFactory.Create(options.ConnectionString, QueueType.Classic, conventionalRouting: false),
        [SQLServer] = (options, _) => SqlServerTransportFactory.Create(options.ConnectionString),
    };

    /// <summary>
    /// Other values ServiceControl accepts for the same transports: type names from older versions, and retired
    /// names it migrates automatically.
    /// </summary>
    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ServiceControl.Transports.RabbitMQ.QuorumConventialRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQQuorumConventionalRouting,
        ["ServiceControl.Transports.RabbitMQ.QuorumDirectRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQQuorumDirectRouting,
        ["ServiceControl.Transports.RabbitMQ.ClassicConventialRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQClassicConventionalRouting,
        ["ServiceControl.Transports.RabbitMQ.ClassicDirectRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQClassicDirectRouting,
        ["RabbitMQ.ConventionalRouting"] = RabbitMQClassicConventionalRouting,
        ["NServiceBus.RabbitMQTransport, NServiceBus.Transports.RabbitMQ"] = RabbitMQClassicConventionalRouting,
        ["ServiceControl.Transports.RabbitMQ.ConventialRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQClassicConventionalRouting,
        ["RabbitMQ.DirectRouting"] = RabbitMQClassicDirectRouting,
        ["ServiceControl.Transports.RabbitMQ.DirectRoutingTopologyRabbitMQTransport, ServiceControl.Transports.RabbitMQ"] = RabbitMQClassicDirectRouting,
        ["NServiceBus.SqlServerTransport, NServiceBus.Transport.SQLServer"] = SQLServer,
        ["NServiceBus.SqlServerTransport, NServiceBus.Transports.SQLServer"] = SQLServer,
        ["ServiceControl.Transports.SQLServer.ServiceControlSQLServerTransport, ServiceControl.Transports.SQLServer"] = SQLServer,
    };

    /// <summary>ServiceControl transport types planned for v1 but not implemented yet.</summary>
    static readonly string[] Planned = ["NetStandardAzureServiceBus"];

    /// <summary>The current name for <paramref name="transportType"/>, or null when it's unknown.</summary>
    public static string? Name(string transportType)
    {
        ArgumentNullException.ThrowIfNull(transportType);
        var trimmed = transportType.Trim();

        if (Factories.Keys.FirstOrDefault(name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase)) is { } name)
        {
            return name;
        }

        return Aliases.TryGetValue(trimmed, out var alias) ? alias : null;
    }

    public static TransportDefinition Create(TransportOptions options, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (Name(options.TransportType) is { } name)
        {
            return Factories[name](options, baseDirectory ?? AppContext.BaseDirectory);
        }

        if (Planned.Contains(options.TransportType, StringComparer.OrdinalIgnoreCase))
        {
            throw new TransportConfigurationException($"TransportType '{options.TransportType}' is not supported yet. Supported: {string.Join(", ", Factories.Keys)}.");
        }

        throw new TransportConfigurationException($"TransportType '{options.TransportType}' is unknown. Use the TransportType value of the ServiceControl Error instance.");
    }

    /// <summary>Settings that work but weaken Hikyaku, to log at startup.</summary>
    public static IReadOnlyList<string> Warnings(TransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return Name(options.TransportType) switch
        {
            LearningTransport => ["The Learning transport is for development only: it keeps messages in a local folder and isn't reliable."],
            RabbitMQQuorumConventionalRouting or RabbitMQQuorumDirectRouting or RabbitMQClassicConventionalRouting or RabbitMQClassicDirectRouting
                => [.. RabbitMQTransportFactory.Warnings(options.ConnectionString)],
            _ => [],
        };
    }
}
