namespace Hikyaku.Storage;

/// <summary>Custom checks failing and succeeding.</summary>
public sealed partial class SubjectStateTracker
{
    /// <summary>Custom check failed and succeeded: notify when the event is newer than the last one for the check.</summary>
    public Task<bool> CustomCheckEvent(string? customCheckId, Guid? hostId, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken = default) =>
        TimestampedEvent(CustomCheckKind, Key(customCheckId, hostId), eventType, occurredAt, cancellationToken);
}
