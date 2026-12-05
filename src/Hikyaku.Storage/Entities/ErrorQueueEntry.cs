namespace Hikyaku.Storage.Entities;

/// <summary>
/// A message moved to Hikyaku's error queue, so it's visible without access to the broker, see docs/design.md
/// section 3.6.
/// </summary>
public sealed class ErrorQueueEntry
{
    public long Id { get; set; }

    public required string MessageId { get; set; }

    public ErrorQueueEntryKind Kind { get; set; }

    public string? MessageType { get; set; }

    public DateTimeOffset MovedAt { get; set; }

    /// <summary>Deliveries only.</summary>
    public Guid? DestinationId { get; set; }

    /// <summary>Deliveries only.</summary>
    public Guid? NotificationId { get; set; }

    /// <summary>The ServiceControl event type, for deliveries too.</summary>
    public string? EventType { get; set; }

    /// <summary>Events only: the failed message ID, endpoint or custom check.</summary>
    public string? Subject { get; set; }

    public string? ExceptionType { get; set; }

    /// <summary>Redacted, see docs/design.md section 5.4.</summary>
    public string? ExceptionMessage { get; set; }

    public DateTimeOffset? AcknowledgedAt { get; set; }

    public string? AcknowledgedBy { get; set; }
}

/// <remarks>Stored by name: values can be reordered or added, but not renamed.</remarks>
public enum ErrorQueueEntryKind
{
    Delivery,
    Event,
}
