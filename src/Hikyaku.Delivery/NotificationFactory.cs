using ServiceControl.Contracts;

namespace Hikyaku.Delivery;

/// <summary>
/// Maps each ServiceControl event to a <see cref="Notification"/>, with the severities from docs/design.md section 2.
/// Events without a timestamp of their own use the time they were received.
/// </summary>
public sealed class NotificationFactory(TimeProvider timeProvider)
{
    /// <summary>
    /// A made-up <c>MessageFailed</c> marked as a test, with every field a real one has, so receivers such as Zapier
    /// can map them before the first real failure.
    /// </summary>
    public Notification Sample() => new()
    {
        NotificationId = Guid.NewGuid(),
        EventType = nameof(MessageFailed),
        Severity = Severity.Error,
        OccurredAt = Now,
        EndpointName = "Hikyaku.Sample",
        Host = "sample-host",
        MessageType = "Hikyaku.Sample.SampleMessage",
        FailedMessageId = Guid.Empty.ToString(),
        ExceptionType = "System.InvalidOperationException",
        ExceptionMessage = "This is a test notification sent by Hikyaku.",
        Test = true,
    };

    public Notification Create(MessageFailed message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new()
        {
            NotificationId = Guid.NewGuid(),
            EventType = nameof(MessageFailed),
            Severity = Severity.Error,
            OccurredAt = Utc(message.FailureDetails?.TimeOfFailure) ?? Now,
            EndpointName = message.ProcessingEndpoint?.Name,
            Host = message.ProcessingEndpoint?.Host,
            HostId = NullIfEmpty(message.ProcessingEndpoint?.HostId),
            MessageType = message.MessageType,
            FailedMessageId = message.FailedMessageId,
            ExceptionType = message.FailureDetails?.Exception?.ExceptionType,
            ExceptionMessage = message.FailureDetails?.Exception?.Message,
        };
    }

    public Notification Create(HeartbeatStopped message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Endpoint(nameof(HeartbeatStopped), Severity.Error, message.DetectedAt, message.EndpointName, message.Host, message.HostId);
    }

    public Notification Create(HeartbeatRestored message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Endpoint(nameof(HeartbeatRestored), Severity.Resolved, message.RestoredAt, message.EndpointName, message.Host, message.HostId);
    }

    public Notification Create(CustomCheckFailed message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Endpoint(nameof(CustomCheckFailed), Severity.Warning, message.FailedAt, message.EndpointName, message.Host, message.HostId) with
        {
            CustomCheckId = message.CustomCheckId,
            Category = message.Category,
            FailureReason = message.FailureReason,
        };
    }

    public Notification Create(CustomCheckSucceeded message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Endpoint(nameof(CustomCheckSucceeded), Severity.Resolved, message.SucceededAt, message.EndpointName, message.Host, message.HostId) with
        {
            CustomCheckId = message.CustomCheckId,
            Category = message.Category,
        };
    }

    public Notification Create(FailedMessagesArchived message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Received(nameof(FailedMessagesArchived), Severity.Info) with { MessageCount = message.FailedMessagesIds?.Length ?? 0 };
    }

    public Notification Create(FailedMessagesUnArchived message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Received(nameof(FailedMessagesUnArchived), Severity.Info) with { MessageCount = message.FailedMessagesIds?.Length ?? 0 };
    }

    public Notification Create(MessageFailureResolvedByRetry message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Received(nameof(MessageFailureResolvedByRetry), Severity.Resolved) with { FailedMessageId = message.FailedMessageId };
    }

    public Notification Create(MessageFailureResolvedManually message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Received(nameof(MessageFailureResolvedManually), Severity.Resolved) with { FailedMessageId = message.FailedMessageId };
    }

    public Notification Create(MessageEditedAndRetried message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return Received(nameof(MessageEditedAndRetried), Severity.Info) with { FailedMessageId = message.FailedMessageId };
    }

    /// <param name="since">When ServiceControl stopped answering: the first check it didn't answer.</param>
    public static Notification ServiceControlUnreachable(Uri serviceControlUrl, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(serviceControlUrl);

        return new()
        {
            NotificationId = Guid.NewGuid(),
            EventType = EventTypes.ServiceControlUnreachable,
            Severity = Severity.Error,
            OccurredAt = since,
            ServiceControlUrl = serviceControlUrl,
        };
    }

    /// <param name="at">The first check ServiceControl answered again.</param>
    public static Notification ServiceControlRestored(Uri serviceControlUrl, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(serviceControlUrl);

        return new()
        {
            NotificationId = Guid.NewGuid(),
            EventType = EventTypes.ServiceControlRestored,
            Severity = Severity.Resolved,
            OccurredAt = at,
            ServiceControlUrl = serviceControlUrl,
        };
    }

    DateTimeOffset Now => timeProvider.GetUtcNow();

    Notification Endpoint(string eventType, Severity severity, DateTime occurredAt, string? endpointName, string? host, Guid hostId) => new()
    {
        NotificationId = Guid.NewGuid(),
        EventType = eventType,
        Severity = severity,
        OccurredAt = Utc(occurredAt) ?? Now,
        EndpointName = endpointName,
        Host = host,
        HostId = NullIfEmpty(hostId),
    };

    Notification Received(string eventType, Severity severity) => new()
    {
        NotificationId = Guid.NewGuid(),
        EventType = eventType,
        Severity = severity,
        OccurredAt = Now,
    };

    /// <summary>
    /// ServiceControl sends UTC times. After JSON deserialization the kind can be unspecified, so it's set explicitly.
    /// </summary>
    internal static DateTimeOffset? Utc(DateTime? value) => value is null || value.Value == default
        ? null
        : new DateTimeOffset(value.Value.Kind == DateTimeKind.Local ? value.Value.ToUniversalTime() : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));

    static Guid? NullIfEmpty(Guid? value) => value is null || value == Guid.Empty ? null : value;
}
