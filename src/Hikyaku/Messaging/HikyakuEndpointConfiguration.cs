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

    /// <param name="onSentToErrorQueue">Records messages moved to the error queue, see docs/design.md section 3.6.</param>
    /// <param name="activity">Records when messages are received, for the health report (section 7.1).</param>
    public static EndpointConfiguration Create(HikyakuSettings settings, StorageConnectionFactory storage, Func<FailedMessage, CancellationToken, Task>? onSentToErrorQueue = null, ProcessingActivity? activity = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(storage);

        ErrorQueueGuard.Validate(settings.ErrorQueue, settings.EndpointName, [settings.ServiceControlErrorQueue]);

        var endpointConfiguration = new EndpointConfiguration(settings.EndpointName);

        var transport = TransportFactory.Create(new TransportOptions(settings.TransportType, settings.ConnectionString, settings.IncludeLearningTransport));
        transport.TransportTransactionMode = TransportTransactionMode.ReceiveOnly; // required by the outbox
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

        if (activity is not null)
        {
            endpointConfiguration.Pipeline.Register(new ProcessingActivityBehavior(activity), "Records when messages are received, for the health report");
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
