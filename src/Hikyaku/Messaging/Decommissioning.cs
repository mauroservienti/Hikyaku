using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Transports;
using NServiceBus.Transport;
using NServiceBus.Unicast.Messages;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging;

/// <summary>
/// <c>--unsubscribe</c>: removes Hikyaku's subscriptions to ServiceControl's events, so they stop piling up in a queue
/// nobody reads, see docs/design.md section 4.6. It only needs the transport: no database, and no web server.
/// </summary>
static partial class Decommissioning
{
    /// <summary>The ServiceControl events Hikyaku subscribes to.</summary>
    public static IReadOnlyList<Type> Events { get; } =
        [.. typeof(MessageFailed).Assembly.GetExportedTypes().Where(type => type.Namespace == HikyakuEndpointConfiguration.ContractsNamespace && EventTypes.ServiceControl.Contains(type.Name))];

    /// <remarks>
    /// Talks to the transport's subscription manager directly: an endpoint would either refuse to unsubscribe
    /// (send-only) or start processing the queue. The receiver is created but never started, so the messages still in
    /// the queue stay there.
    /// </remarks>
    public static async Task<int> Unsubscribe(HikyakuSettings settings, ILoggerFactory loggerFactory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var logger = loggerFactory.CreateLogger("Hikyaku.Decommissioning");

        var transport = TransportFactory.Create(settings.TransportOptions());
        var hostSettings = new HostSettings(
            settings.EndpointName,
            Environment.MachineName,
            new StartupDiagnosticEntries(),
            (message, exception, _) => LogCriticalError(logger, message, exception),
            setupInfrastructure: false);
        var receiver = new ReceiveSettings(ReceiverId, new QueueAddress(settings.EndpointName), usePublishSubscribe: true, purgeOnStartup: false, settings.ErrorQueue);

        var infrastructure = await transport.Initialize(hostSettings, [receiver], [], cancellationToken).ConfigureAwait(false);
        try
        {
            var subscriptions = infrastructure.Receivers[ReceiverId].Subscriptions
                ?? throw new InvalidOperationException($"The {settings.TransportType} transport doesn't support publish/subscribe.");

            foreach (var type in Events)
            {
                await subscriptions.Unsubscribe(new MessageMetadata(type, [type]), new NServiceBus.Extensibility.ContextBag(), cancellationToken).ConfigureAwait(false);
                LogUnsubscribed(logger, type.Name);
            }
        }
        finally
        {
            await infrastructure.Shutdown(cancellationToken).ConfigureAwait(false);
        }

        LogDone(logger, settings.EndpointName);
        return 0;
    }

    const string ReceiverId = "Main";

    [LoggerMessage(Level = LogLevel.Error, Message = "The transport reported a critical error: {Message}")]
    static partial void LogCriticalError(ILogger logger, string message, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unsubscribed from {EventType}")]
    static partial void LogUnsubscribed(ILogger logger, string eventType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Hikyaku no longer receives ServiceControl's events. Messages already in the {Queue} queue were left there: delete the queue when it's no longer needed.")]
    static partial void LogDone(ILogger logger, string queue);
}
