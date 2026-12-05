namespace Hikyaku.Storage;

/// <summary>Endpoint instances: heartbeats stopping and being restored.</summary>
public sealed partial class SubjectStateTracker
{
    /// <summary>Heartbeat stopped and restored: notify when the event is newer than the last one for the instance.</summary>
    public Task<bool> EndpointEvent(string? endpointName, Guid? hostId, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken = default) =>
        TimestampedEvent(EndpointKind, Key(endpointName, hostId), eventType, occurredAt, cancellationToken);
}
