namespace Hikyaku.Storage.Entities;

/// <summary>
/// Delivery metadata only: no payload and no response body, see docs/design.md section 5.6.
/// </summary>
public sealed class DeliveryLogEntry
{
    public long Id { get; set; }

    public Guid NotificationId { get; set; }

    public Guid DestinationId { get; set; }

    public required string EventType { get; set; }

    public DeliveryOutcome Outcome { get; set; }

    public int Attempt { get; set; }

    public int? HttpStatus { get; set; }

    public int? DurationMs { get; set; }

    public string? ErrorCategory { get; set; }

    /// <summary><see cref="DeliveryOutcome.Throttled"/> only: when the delivery is scheduled to go out.</summary>
    public DateTimeOffset? ScheduledFor { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>See docs/design.md sections 3.4 and 3.5.</summary>
/// <remarks>Stored by name: values can be reordered or added, but not renamed.</remarks>
public enum DeliveryOutcome
{
    Delivered,
    Rejected,
    Blocked,
    Skipped,
    Exhausted,
    Suppressed,
    Throttled,
}
