namespace Hikyaku.Storage.Entities;

/// <summary>
/// The last notified state of a subject, see docs/design.md section 3.3.
/// </summary>
public sealed class SubjectState
{
    public required string Kind { get; set; }

    public required string SubjectKey { get; set; }

    /// <summary>Failed messages only: the <c>TimeOfFailure</c> of the latest <c>MessageFailed</c> seen.</summary>
    public DateTimeOffset? Generation { get; set; }

    public required string LastEventType { get; set; }

    /// <summary>Endpoints and custom checks only: the time of the last event.</summary>
    public DateTimeOffset? LastEventAt { get; set; }

    /// <summary>
    /// Failed messages only: the endpoint the message failed in, from its latest <c>MessageFailed</c>. Null when the
    /// failure predates Hikyaku.
    /// </summary>
    public string? EndpointName { get; set; }

    /// <summary>Failed messages only: the failed message's type, from its latest <c>MessageFailed</c>.</summary>
    public string? MessageType { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token.</summary>
    public int Version { get; set; }
}
