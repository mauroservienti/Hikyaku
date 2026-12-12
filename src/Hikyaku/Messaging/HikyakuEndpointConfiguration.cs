using Hikyaku.Configuration;
using Hikyaku.Health;
using Hikyaku.Storage;
using Hikyaku.Transports;
using NServiceBus.Faults;
using NpgsqlTypes;
using Npgsql;

namespace Hikyaku.Messaging;

/// <summary>
/// Builds the NServiceBus endpoint configuration, see docs/design.md section 4.5.
/// </summary>
static class HikyakuEndpointConfiguration
{
    public const string ContractsNamespace = "ServiceControl.Contracts";

    /// <summary>The log category of NServiceBus's startup diagnostics.</summary>
    public const string StartupDiagnosticsCategory = "Hikyaku.StartupDiagnostics";

    /// <param name="onSentToErrorQueue">Records messages moved to the error queue, see docs/design.md section 3.6.</param>
    /// <param name="activity">Records when messages are received, for the health report (section 7.1).</param>
    /// <param name="setupOnly">For <c>--setup</c>, which creates the queues without starting the endpoint.</param>
    public static EndpointConfiguration Create(HikyakuSettings settings, StorageConnectionFactory storage, Func<FailedMessage, CancellationToken, Task>? onSentToErrorQueue = null, ProcessingActivity? activity = null, bool setupOnly = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(storage);

        ErrorQueueGuard.Validate(settings.ErrorQueue, settings.EndpointName, [settings.ServiceControlErrorQueue]);

        var endpointConfiguration = new EndpointConfiguration(settings.EndpointName);

        var transport = TransportFactory.Create(settings.TransportOptions());
        transport.TransportTransactionMode = TransportTransactionMode.ReceiveOnly; // required by the outbox
        if (setupOnly && transport is RabbitMQTransport rabbitMQ)
        {
            // The transport checks the input queue's delivery limit before the installers create the queue, so
            // --setup would fail on a new broker. Normal runs still check it.
            rabbitMQ.ValidateDeliveryLimits = false;
        }
        endpointConfiguration.UseTransport(transport);

        // ServiceControl publishes its integration events as JSON, and they don't implement IEvent
        endpointConfiguration.UseSerialization<SystemJsonSerializer>();
        endpointConfiguration.Conventions().DefiningEventsAs(IsEvent);

        endpointConfiguration.SendFailedMessagesTo(settings.ErrorQueue);
        var recoverability = endpointConfiguration.Recoverability();
        recoverability.CustomPolicy(DeliveryRecoverability.Policy);
        if (onSentToErrorQueue is not null)
        {
            recoverability.Failed(failed => failed.OnMessageSentToErrorQueue(onSentToErrorQueue));
        }
        endpointConfiguration.LimitMessageProcessingConcurrencyTo(settings.MaximumConcurrencyLevel);
        // No auditing: processing these events must not show up in ServiceControl audit data

        // The startup diagnostics go to the log, which a container collects, and not to a .diagnostics folder: the
        // image's user can't write next to the application, and a file there would be lost with the container. At
        // Debug, because they're about 70 KB and only support needs them: docs/deployment.md says how to see them.
        endpointConfiguration.CustomDiagnosticsWriter((diagnostics, _) =>
        {
            NServiceBus.Logging.LogManager.GetLogger(StartupDiagnosticsCategory).Debug(diagnostics);
            return Task.CompletedTask;
        });

        if (activity is not null)
        {
            endpointConfiguration.Pipeline.Register(new ProcessingActivityBehavior(activity), "Records when messages are received, for the health report");

            // NServiceBus logs critical errors and keeps retrying, which is what Hikyaku wants. Recording them lets the
            // health report show a transport that went away after startup, see docs/design.md section 7.1.
            endpointConfiguration.DefineCriticalErrorAction((context, _) =>
            {
                activity.CriticalError(context.Error);
                return Task.CompletedTask;
            });
        }

        var persistence = endpointConfiguration.UsePersistence<SqlPersistence>();
        if (storage.Engine == DatabaseEngine.PostgreSQL)
        {
            var dialect = persistence.SqlDialect<SqlDialect.PostgreSql>();
            dialect.Schema(settings.Database.Schema);
            dialect.JsonBParameterModifier(parameter => ((NpgsqlParameter)parameter).NpgsqlDbType = NpgsqlDbType.Jsonb);
        }
        else
        {
            var dialect = persistence.SqlDialect<SqlDialect.MsSqlServer>();
            dialect.Schema(settings.Database.Schema);
        }

        persistence.ConnectionBuilder(storage.CreateConnection);

        var outbox = endpointConfiguration.EnableOutbox();
        outbox.KeepDeduplicationDataFor(settings.Outbox.DeduplicationWindow);

        return endpointConfiguration;
    }

    internal static bool IsEvent(Type type) =>
        typeof(IEvent).IsAssignableFrom(type) || (type.Namespace?.StartsWith(ContractsNamespace, StringComparison.Ordinal) ?? false);
}
