using Hikyaku.Storage.Entities;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Hikyaku.Health;

/// <summary>Hikyaku's own health, see docs/design.md section 7.1.</summary>
/// <param name="Status">The worst status of the checks.</param>
sealed record HealthReport(
    HealthStatus Status,
    DateTimeOffset CheckedAt,
    InstanceInfo Instance,
    TransportCheck Transport,
    DatabaseCheck Database,
    ServiceControlCheck ServiceControl,
    DeliveriesCheck Deliveries,
    ErrorQueueCheck ErrorQueue,
    SecretsCheck Secrets);

sealed record InstanceInfo(string Version, DateTimeOffset StartedAt, string EndpointName, string TransportType, string StorageType);

/// <param name="LastMessageReceivedAt">Since startup; null when nothing was received yet.</param>
/// <param name="LastCriticalErrorAt">When NServiceBus last raised a critical error, such as repeated receive failures.</param>
sealed record TransportCheck(HealthStatus Status, string? Description, bool EndpointStarted, string InputQueue, DateTimeOffset? LastMessageReceivedAt, DateTimeOffset? LastCriticalErrorAt, string? LastCriticalError);

/// <param name="PendingScripts">Schema scripts that <c>--setup</c> still has to apply.</param>
sealed record DatabaseCheck(HealthStatus Status, string? Description, bool Reachable, int? RoundTripMs, IReadOnlyList<string> PendingScripts);

/// <param name="LastEvents">When each event type was last received, since startup.</param>
/// <param name="NoEventsWarningAfter">How long without any event before the check reports that it's quiet.</param>
/// <param name="Reachable">Whether ServiceControl answered over HTTP; null when <c>ServiceControl.Url</c> isn't set.</param>
/// <param name="QuietSince">
/// Set when no event arrived for <paramref name="NoEventsWarningAfter"/>: since the last event, or since startup. A notice,
/// not a problem: a system where nothing fails sends no events. It doesn't change <paramref name="Status"/>.
/// </param>
sealed record ServiceControlCheck(HealthStatus Status, string? Description, Uri? Url, DateTimeOffset? LastEventAt, IReadOnlyDictionary<string, DateTimeOffset> LastEvents, TimeSpan NoEventsWarningAfter, bool? Reachable = null, DateTimeOffset? QuietSince = null);

sealed record DeliveriesCheck(HealthStatus Status, string? Description, int ConsecutiveFailuresWarning, IReadOnlyList<DestinationDeliveries> Destinations);

/// <param name="ConsecutiveFailures">Failed deliveries since the last successful one.</param>
/// <param name="LastHour">Deliveries per outcome in the last hour.</param>
/// <param name="Last24Hours">Deliveries per outcome in the last 24 hours.</param>
/// <param name="Waiting">Throttled deliveries whose slot is still ahead, see docs/design.md section 3.5.</param>
/// <param name="WaitingUntil">The slot of the last of them.</param>
sealed record DestinationDeliveries(
    Guid DestinationId,
    string Name,
    bool Enabled,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    int ConsecutiveFailures,
    IReadOnlyDictionary<DeliveryOutcome, int> LastHour,
    IReadOnlyDictionary<DeliveryOutcome, int> Last24Hours,
    int Waiting,
    DateTimeOffset? WaitingUntil);

sealed record ErrorQueueCheck(HealthStatus Status, string? Description, int Unacknowledged);

/// <param name="ActiveKeyExpiresAt">When the key that encrypts new secrets expires; a new one is created before then.</param>
sealed record SecretsCheck(HealthStatus Status, string? Description, DateTimeOffset? ActiveKeyExpiresAt);
