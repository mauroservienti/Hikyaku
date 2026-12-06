using RabbitMQ.Client;

namespace Hikyaku.Transports;

/// <summary>
/// Configures RabbitMQ the way ServiceControl does, so Hikyaku binds to the exchanges ServiceControl publishes to, see
/// docs/design.md section 4.4. Unlike ServiceControl, delayed delivery stays on: Hikyaku's retries need it.
/// </summary>
static class RabbitMQTransportFactory
{
    /// <summary>ServiceControl's own options, which the RabbitMQ connection string parser ignores.</summary>
    public const string DisableRemoteCertificateValidation = "DisableRemoteCertificateValidation";
    public const string UseExternalAuthMechanism = "UseExternalAuthMechanism";
    public const string ValidateDeliveryLimits = "ValidateDeliveryLimits";
    public const string ManagementApiUrl = "ManagementApiUrl";
    public const string ManagementApiUserName = "ManagementApiUserName";
    public const string ManagementApiPassword = "ManagementApiPassword";

    public static RabbitMQTransport Create(string? connectionString, QueueType queueType, bool conventionalRouting)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new TransportConfigurationException("RabbitMQ needs a connection string (HIKYAKU_CONNECTIONSTRING): use the one of the ServiceControl Error instance.");
        }

        var topology = conventionalRouting ? RoutingTopology.Conventional(queueType) : RoutingTopology.Direct(queueType);
        var transport = new RabbitMQTransport(topology, connectionString)
        {
            TransportTransactionMode = TransportTransactionMode.ReceiveOnly,
        };

        // An AMQP URI carries no options of ServiceControl's
        if (connectionString.StartsWith("amqp", StringComparison.OrdinalIgnoreCase))
        {
            return transport;
        }

        var options = Options(connectionString);

        transport.ValidateDeliveryLimits = options.Flag(ValidateDeliveryLimits, whenMissing: true);

        if (ManagementApi(options) is { } managementApi)
        {
            transport.ManagementApiConfiguration = managementApi;
        }

        transport.ValidateRemoteCertificate = !options.Flag(DisableRemoteCertificateValidation);

        if (options.Flag(UseExternalAuthMechanism))
        {
            transport.AuthMechanisms = [new ExternalMechanismFactory()];
        }

        return transport;
    }

    /// <summary>
    /// The management API settings, when the connection string has any. Otherwise the transport infers them from the
    /// broker connection, as in ServiceControl.
    /// </summary>
    static ManagementApiConfiguration? ManagementApi(Dictionary<string, string> options)
    {
        options.TryGetValue(ManagementApiUrl, out var url);
        options.TryGetValue(ManagementApiUserName, out var userName);
        options.TryGetValue(ManagementApiPassword, out var password);

        if (string.IsNullOrWhiteSpace(userName) != string.IsNullOrWhiteSpace(password))
        {
            throw new TransportConfigurationException($"Set both {ManagementApiUserName} and {ManagementApiPassword} in the RabbitMQ connection string, or neither.");
        }

        var hasUrl = !string.IsNullOrWhiteSpace(url);
        var hasCredentials = !string.IsNullOrWhiteSpace(userName);

        try
        {
            return (hasUrl, hasCredentials) switch
            {
                (true, true) => new ManagementApiConfiguration(url!, userName!, password!),
                (true, false) => new ManagementApiConfiguration(url!),
                (false, true) => new ManagementApiConfiguration(userName!, password!),
                _ => null,
            };
        }
        catch (ArgumentException)
        {
            throw new TransportConfigurationException($"{ManagementApiUrl} in the RabbitMQ connection string isn't a valid URL.");
        }
    }

    public static IEnumerable<string> Warnings(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.StartsWith("amqp", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        if (Options(connectionString).Flag(DisableRemoteCertificateValidation))
        {
            yield return "DisableRemoteCertificateValidation is set: Hikyaku doesn't check the RabbitMQ broker's certificate, so it can't tell the broker from an impostor.";
        }
    }

    static Dictionary<string, string> Options(string connectionString)
    {
        try
        {
            return ConnectionStringOptions.Read(connectionString);
        }
        catch (ArgumentException exception)
        {
            throw new TransportConfigurationException($"The RabbitMQ connection string isn't valid: {exception.Message}");
        }
    }
}
