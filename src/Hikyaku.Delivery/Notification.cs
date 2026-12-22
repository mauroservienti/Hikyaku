namespace Hikyaku.Delivery;

/// <summary>
/// The normalized form of a ServiceControl event, see docs/design.md section 3.2. Later stages and the outbound payload
/// use only this record, never the raw event.
/// </summary>
public sealed record Notification
{
    /// <summary>Assigned once by the event handler and kept across retries, see section 3.3.</summary>
    public Guid NotificationId { get; init; }

    public required string EventType { get; init; }

    public Severity Severity { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public string? EndpointName { get; init; }

    public string? Host { get; init; }

    public Guid? HostId { get; init; }

    public string? MessageType { get; init; }

    public string? FailedMessageId { get; init; }

    public string? ExceptionType { get; init; }

    /// <summary>Forwarded only when the destination allows it, see section 5.6.</summary>
    public string? ExceptionMessage { get; init; }

    public string? CustomCheckId { get; init; }

    public string? Category { get; init; }

    /// <summary>Forwarded only when the destination allows it, see section 5.6.</summary>
    public string? FailureReason { get; init; }

    /// <summary>
    /// <see cref="EventTypes.ServiceControlUnreachable"/> and <see cref="EventTypes.ServiceControlRestored"/>: the
    /// ServiceControl instance Hikyaku checks, <c>ServiceControl:Url</c>.
    /// </summary>
    public Uri? ServiceControlUrl { get; init; }

    /// <summary>Archive and unarchive events: how many listed messages changed state, see section 3.3.</summary>
    public int? MessageCount { get; init; }

    /// <summary>
    /// Deliveries to this destination its rate limit suppressed since the previous one that went out, see section 3.5.
    /// </summary>
    public int? SuppressedCount { get; init; }

    /// <summary>A sample sent from the API to try a destination, not a real event, see section 7.</summary>
    public bool Test { get; init; }
}

/// <remarks>
/// The values are explicit because they travel as numbers in queued messages, which can wait for hours, and because
/// rules compare them against a minimum severity. Never change a value; the gaps leave room for new levels.
/// </remarks>
public enum Severity
{
    Info = 10,
    Resolved = 20,
    Warning = 30,
    Error = 40,
}
