using System.Globalization;
using System.Text.Json;
using ServiceControl.Contracts;

namespace Hikyaku.Delivery.Payload;

/// <summary>How a destination wants its payload, see docs/design.md sections 5.6 and 6.3.</summary>
/// <param name="IncludeExceptionText">Forward exception messages and custom check failure reasons, which can contain business data.</param>
/// <param name="ServicePulseUrl">When set, payloads carry a link to the relevant ServicePulse page.</param>
public sealed record PayloadOptions(bool IncludeExceptionText, Uri? ServicePulseUrl);

/// <summary>
/// Renders the outbound JSON payload, schema version 1, see docs/design.md section 6.3. The payload is flat because
/// Zapier works best with flat JSON, and fields that don't apply are omitted, not null.
/// </summary>
public static class PayloadRenderer
{
    public const int SchemaVersion = 1;

    public static byte[] Render(Notification notification, PayloadOptions options)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(options);

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", SchemaVersion);
            json.WriteString("notificationId", notification.NotificationId);
            json.WriteString("eventType", notification.EventType);
            json.WriteString("severity", notification.Severity.ToString().ToLowerInvariant());
            json.WriteString("occurredAt", notification.OccurredAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            json.WriteString("title", Title(notification));
            WriteIfPresent(json, "endpointName", notification.EndpointName);
            WriteIfPresent(json, "host", notification.Host);
            WriteIfPresent(json, "messageType", notification.MessageType);
            WriteIfPresent(json, "failedMessageId", notification.FailedMessageId);
            WriteIfPresent(json, "exceptionType", notification.ExceptionType);
            WriteIfPresent(json, "customCheckId", notification.CustomCheckId);
            WriteIfPresent(json, "category", notification.Category);
            WriteIfPresent(json, "serviceControlUrl", notification.ServiceControlUrl?.AbsoluteUri);

            if (options.IncludeExceptionText)
            {
                WriteIfPresent(json, "exceptionMessage", notification.ExceptionMessage);
                WriteIfPresent(json, "failureReason", notification.FailureReason);
            }

            if (notification.MessageCount is { } count)
            {
                json.WriteNumber("messageCount", count);
            }

            if (notification.SuppressedCount is { } suppressed)
            {
                json.WriteNumber("suppressedCount", suppressed);
            }

            WriteIfPresent(json, "servicePulseUrl", ServicePulseLinks.For(notification, options.ServicePulseUrl)?.AbsoluteUri);

            if (notification.Test)
            {
                json.WriteBoolean("test", true);
            }

            json.WriteString("source", "hikyaku");
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    internal static string Title(Notification notification) => notification.EventType switch
    {
        nameof(MessageFailed) => $"{notification.MessageType ?? "A message"} failed in {notification.EndpointName ?? "an endpoint"}",
        nameof(HeartbeatStopped) => $"{Instance(notification)} stopped sending heartbeats",
        nameof(HeartbeatRestored) => $"{Instance(notification)} is sending heartbeats again",
        nameof(CustomCheckFailed) => $"Custom check '{notification.CustomCheckId}' failed in {notification.EndpointName ?? "an endpoint"}",
        nameof(CustomCheckSucceeded) => $"Custom check '{notification.CustomCheckId}' succeeded in {notification.EndpointName ?? "an endpoint"}",
        nameof(FailedMessagesArchived) => $"{Messages(notification)} archived",
        nameof(FailedMessagesUnArchived) => $"{Messages(notification)} restored from the archive",
        nameof(MessageFailureResolvedByRetry) => $"{FailedMessage(notification)} was resolved by a retry",
        nameof(MessageFailureResolvedManually) => $"{FailedMessage(notification)} was marked as resolved",
        nameof(MessageEditedAndRetried) => $"{FailedMessage(notification)} was edited and retried",
        EventTypes.ServiceControlUnreachable => "ServiceControl isn't answering",
        EventTypes.ServiceControlRestored => "ServiceControl is answering again",
        _ => notification.EventType,
    };

    static string Instance(Notification notification) =>
        notification.Host is null ? notification.EndpointName ?? "An endpoint" : $"{notification.EndpointName} on {notification.Host}";

    /// <summary>
    /// "Failed Sales.PlaceOrder in Sales" when the failure was seen, "Failed message {id}" when it predates Hikyaku.
    /// </summary>
    static string FailedMessage(Notification notification) => (notification.MessageType, notification.EndpointName) switch
    {
        ({ } type, { } endpoint) => $"Failed {type} in {endpoint}",
        (null, { } endpoint) => $"Failed message {notification.FailedMessageId} in {endpoint}",
        _ => $"Failed message {notification.FailedMessageId}",
    };

    static string Messages(Notification notification)
    {
        var count = notification.MessageCount == 1 ? "1 failed message" : $"{notification.MessageCount ?? 0} failed messages";
        return notification.EndpointName is { } endpoint ? $"{count} from {endpoint}" : count;
    }

    static void WriteIfPresent(Utf8JsonWriter json, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            json.WriteString(name, value);
        }
    }
}
