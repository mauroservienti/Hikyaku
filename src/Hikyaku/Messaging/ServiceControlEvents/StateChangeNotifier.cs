using Hikyaku.Delivery;
using Hikyaku.Storage;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>
/// What every ServiceControl event handler does once it has normalized its event: skip re-sent duplicates by comparing
/// with the subject's last notified state (docs/design.md section 3.3), and notify state changes. Fan-out to
/// destinations comes next.
/// </summary>
sealed partial class StateChangeNotifier(HandlerStorage storage, TimeProvider timeProvider, ILogger<StateChangeNotifier> logger)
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

        Notify(notification);
    }

    /// <summary>
    /// Archive and unarchive events list many failed messages: the event is notified with the number that changed,
    /// or skipped when none did.
    /// </summary>
    public async Task NotifyIfAnyChanged(IMessageHandlerContext context, Notification notification, string[] failedMessageIds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(failedMessageIds);

        await using var db = storage.CreateDbContext(context);
        var changed = await new SubjectStateTracker(db, timeProvider).FailedMessagesEvent(failedMessageIds, notification.EventType, context.CancellationToken).ConfigureAwait(false);

        if (changed == 0)
        {
            LogDuplicateBatch(logger, notification.EventType, failedMessageIds.Length);
            return;
        }

        Notify(notification with { MessageCount = changed });
    }

    void Notify(Notification notification) =>
        LogNotify(logger, notification.EventType, notification.NotificationId, notification.FailedMessageId ?? notification.CustomCheckId ?? notification.EndpointName);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventType} for {Subject} is a state change, notification {NotificationId}")]
    static partial void LogNotify(ILogger logger, string eventType, Guid notificationId, string? subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Subject} matches the last notified state, skipped")]
    static partial void LogDuplicate(ILogger logger, string eventType, string? subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Count} messages matches the last notified state of all of them, skipped")]
    static partial void LogDuplicateBatch(ILogger logger, string eventType, int count);
}
