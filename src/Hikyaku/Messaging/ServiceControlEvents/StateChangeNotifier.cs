using Hikyaku.Delivery;
using Hikyaku.Messaging.RateLimiting;
using Hikyaku.Storage;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>
/// What every ServiceControl event handler does once it has normalized its event: skip re-sent duplicates by comparing
/// with the subject's last notified state (docs/design.md section 3.3), and fan each state change out as one
/// <see cref="ForwardNotification"/> per matching destination, in the same outbox transaction as the state change.
/// </summary>
sealed partial class StateChangeNotifier(HandlerStorage storage, RuleCache rules, TimeProvider timeProvider, ILogger<StateChangeNotifier> logger)
{
    /// <param name="subject">The failed message, endpoint or custom check. Without one there's no state to compare with, so the event is notified.</param>
    /// <param name="isChange">Checks the subject's state and records the new one when it changed.</param>
    public async Task NotifyIfChanged(IMessageHandlerContext context, Notification notification, string? subject, Func<SubjectStateTracker, CancellationToken, Task<bool>> isChange)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(isChange);

        if (!string.IsNullOrEmpty(subject))
        {
            await using var db = storage.CreateDbContext(context);
            if (!await isChange(new SubjectStateTracker(db, timeProvider), context.CancellationToken).ConfigureAwait(false))
            {
                LogDuplicate(logger, notification.EventType, subject);
                return;
            }
        }

        await Notify(context, notification).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolved by retry, resolved manually, edited and retried: these events carry only the failed message ID, so the
    /// notification takes the endpoint and message type recorded by the message's <c>MessageFailed</c>. Rules with an
    /// endpoint pattern then match them as they match the failure.
    /// </summary>
    public async Task NotifyIfFailedMessageChanged(IMessageHandlerContext context, Notification notification)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(notification);

        if (string.IsNullOrEmpty(notification.FailedMessageId))
        {
            await Notify(context, notification).ConfigureAwait(false);
            return;
        }

        await using var db = storage.CreateDbContext(context);
        var origin = await new SubjectStateTracker(db, timeProvider).FailedMessageEvent(notification.FailedMessageId, notification.EventType, context.CancellationToken).ConfigureAwait(false);

        if (origin is null)
        {
            LogDuplicate(logger, notification.EventType, notification.FailedMessageId);
            return;
        }

        await Notify(context, notification with
        {
            EndpointName = notification.EndpointName ?? origin.EndpointName,
            MessageType = notification.MessageType ?? origin.MessageType,
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Archive and unarchive events list many failed messages, possibly from several endpoints: the event is notified
    /// once per endpoint, with the number of its messages that changed, so rules with an endpoint pattern match as they
    /// do for the failures. Messages whose failure predates Hikyaku make one notification without an endpoint. The
    /// event is skipped when no message changed.
    /// </summary>
    public async Task NotifyIfAnyChanged(IMessageHandlerContext context, Notification notification, string[] failedMessageIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(failedMessageIds);

        await using var db = storage.CreateDbContext(context);
        var changes = await new SubjectStateTracker(db, timeProvider).FailedMessagesEvent(failedMessageIds, notification.EventType, context.CancellationToken).ConfigureAwait(false);

        if (changes.Count == 0)
        {
            LogDuplicateBatch(logger, notification.EventType, failedMessageIds.Length);
            return;
        }

        for (var i = 0; i < changes.Count; i++)
        {
            // Each notification needs its own ID, the receivers' idempotency key
            await Notify(context, notification with
            {
                NotificationId = i == 0 ? notification.NotificationId : Guid.NewGuid(),
                EndpointName = changes[i].EndpointName,
                MessageCount = changes[i].Count,
            }).ConfigureAwait(false);
        }
    }

    async Task Notify(IMessageHandlerContext context, Notification notification)
    {
        var destinations = RuleMatcher.Match(notification, await rules.Get(context.CancellationToken).ConfigureAwait(false));
        var rateLimits = await rules.GetRateLimits(context.CancellationToken).ConfigureAwait(false);

        foreach (var destinationId in destinations)
        {
            // A rate-limited destination's saga decides when the delivery goes out (section 3.5)
            object message = rateLimits.TryGetValue(destinationId, out var rateLimit)
                ? new RequestDelivery { DestinationId = destinationId, Notification = notification, RateLimit = rateLimit }
                : new ForwardNotification { DestinationId = destinationId, Notification = notification };
            await context.SendLocal(message).ConfigureAwait(false);
        }

        LogNotify(logger, notification.EventType, notification.FailedMessageId ?? notification.CustomCheckId ?? notification.EndpointName ?? notification.ServiceControlUrl?.AbsoluteUri, notification.NotificationId, destinations.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventType} for {Subject} is a state change: notification {NotificationId} goes to {DestinationCount} destinations")]
    static partial void LogNotify(ILogger logger, string eventType, string? subject, Guid notificationId, int destinationCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Subject} matches the last notified state, skipped")]
    static partial void LogDuplicate(ILogger logger, string eventType, string? subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Count} messages matches the last notified state of all of them, skipped")]
    static partial void LogDuplicateBatch(ILogger logger, string eventType, int count);
}
