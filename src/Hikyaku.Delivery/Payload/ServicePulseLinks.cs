namespace Hikyaku.Delivery.Payload;

/// <summary>
/// Deep links into ServicePulse 2.x, see docs/design.md section 6.4. The routes come from
/// <c>src/Frontend/src/router/routeLinks.ts</c> in the ServicePulse repository and are identical in every 2.x release.
/// ServicePulse uses hash-based routing.
/// </summary>
public static class ServicePulseLinks
{
    public static Uri? For(Notification notification, Uri? servicePulseUrl)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (servicePulseUrl is null)
        {
            return null;
        }

        var route = notification.EventType switch
        {
            "MessageFailed" or "MessageFailureResolvedByRetry" or "MessageFailureResolvedManually" or "MessageEditedAndRetried"
                when !string.IsNullOrEmpty(notification.FailedMessageId) => $"messages/{Uri.EscapeDataString(notification.FailedMessageId)}",
            "HeartbeatStopped" or "HeartbeatRestored"
                when !string.IsNullOrEmpty(notification.EndpointName) => $"heartbeats/instances/{Uri.EscapeDataString(notification.EndpointName)}",
            "CustomCheckFailed" or "CustomCheckSucceeded" => "custom-checks",
            "FailedMessagesArchived" => "failed-messages/all-deleted-messages",
            "FailedMessagesUnArchived" => "failed-messages/all-failed-messages",
            _ => null,
        };

        return route is null ? null : new Uri($"{servicePulseUrl.AbsoluteUri.TrimEnd('/')}/#/{route}");
    }
}
