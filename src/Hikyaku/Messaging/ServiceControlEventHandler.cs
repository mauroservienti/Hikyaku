using Hikyaku.Delivery;
using Hikyaku.Storage;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging;

/// <summary>
/// Receives every ServiceControl integration event, normalizes it, and skips re-sent duplicates by comparing with the
/// subject's last notified state (docs/design.md section 3.3). Fan-out to destinations comes next.
/// </summary>
sealed partial class ServiceControlEventHandler(
    NotificationFactory notifications,
    HandlerStorage storage,
    TimeProvider timeProvider,
    ILogger<ServiceControlEventHandler> logger) :
    IHandleMessages<MessageFailed>,
    IHandleMessages<HeartbeatStopped>,
    IHandleMessages<HeartbeatRestored>,
    IHandleMessages<CustomCheckFailed>,
    IHandleMessages<CustomCheckSucceeded>,
    IHandleMessages<FailedMessagesArchived>,
    IHandleMessages<FailedMessagesUnArchived>,
    IHandleMessages<MessageFailureResolvedByRetry>,
    IHandleMessages<MessageFailureResolvedManually>,
    IHandleMessages<MessageEditedAndRetried>
{
    public Task Handle(MessageFailed message, IMessageHandlerContext context)
    {
        var notification = notifications.Create(message);
        return Process(context, notification, (tracker, ct) => tracker.MessageFailed(message.FailedMessageId, notification.OccurredAt, ct), message.FailedMessageId);
    }

    public Task Handle(HeartbeatStopped message, IMessageHandlerContext context) => Endpoint(context, notifications.Create(message));

    public Task Handle(HeartbeatRestored message, IMessageHandlerContext context) => Endpoint(context, notifications.Create(message));

    public Task Handle(CustomCheckFailed message, IMessageHandlerContext context) => CustomCheck(context, notifications.Create(message));

    public Task Handle(CustomCheckSucceeded message, IMessageHandlerContext context) => CustomCheck(context, notifications.Create(message));

    public Task Handle(FailedMessagesArchived message, IMessageHandlerContext context) =>
        FailedMessages(context, notifications.Create(message), message.FailedMessagesIds ?? []);

    public Task Handle(FailedMessagesUnArchived message, IMessageHandlerContext context) =>
        FailedMessages(context, notifications.Create(message), message.FailedMessagesIds ?? []);

    public Task Handle(MessageFailureResolvedByRetry message, IMessageHandlerContext context) => FailedMessage(context, notifications.Create(message));

    public Task Handle(MessageFailureResolvedManually message, IMessageHandlerContext context) => FailedMessage(context, notifications.Create(message));

    public Task Handle(MessageEditedAndRetried message, IMessageHandlerContext context) => FailedMessage(context, notifications.Create(message));

    Task FailedMessage(IMessageHandlerContext context, Notification notification) =>
        Process(context, notification, (tracker, ct) => tracker.FailedMessageEvent(notification.FailedMessageId!, notification.EventType, ct), notification.FailedMessageId);

    Task Endpoint(IMessageHandlerContext context, Notification notification) =>
        Process(context, notification, (tracker, ct) => tracker.EndpointEvent(notification.EndpointName, notification.HostId, notification.EventType, notification.OccurredAt, ct), notification.EndpointName);

    Task CustomCheck(IMessageHandlerContext context, Notification notification) =>
        Process(context, notification, (tracker, ct) => tracker.CustomCheckEvent(notification.CustomCheckId, notification.HostId, notification.EventType, notification.OccurredAt, ct), notification.CustomCheckId);

    async Task FailedMessages(IMessageHandlerContext context, Notification notification, string[] failedMessageIds)
    {
        await using var db = storage.CreateDbContext(context);
        var changed = await new SubjectStateTracker(db, timeProvider).FailedMessagesEvent(failedMessageIds, notification.EventType, context.CancellationToken).ConfigureAwait(false);

        if (changed == 0)
        {
            LogDuplicateBatch(logger, notification.EventType, failedMessageIds.Length);
            return;
        }

        Notify(notification with { MessageCount = changed });
    }

    /// <param name="subject">Without a subject there's no state to compare with, so the event is notified.</param>
    async Task Process(IMessageHandlerContext context, Notification notification, Func<SubjectStateTracker, CancellationToken, Task<bool>> isChange, string? subject)
    {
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

    void Notify(Notification notification) =>
        LogNotify(logger, notification.EventType, notification.NotificationId, notification.FailedMessageId ?? notification.CustomCheckId ?? notification.EndpointName);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventType} for {Subject} is a state change, notification {NotificationId}")]
    static partial void LogNotify(ILogger logger, string eventType, Guid notificationId, string? subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Subject} matches the last notified state, skipped")]
    static partial void LogDuplicate(ILogger logger, string eventType, string? subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{EventType} for {Count} messages matches the last notified state of all of them, skipped")]
    static partial void LogDuplicateBatch(ILogger logger, string eventType, int count);
}
