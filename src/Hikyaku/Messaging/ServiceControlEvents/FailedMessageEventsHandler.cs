using Hikyaku.Delivery;
using Hikyaku.Storage;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>A failed message failing, being resolved, or being edited and retried.</summary>
sealed class FailedMessageEventsHandler(NotificationFactory notifications, StateChangeNotifier notifier) :
    IHandleMessages<MessageFailed>,
    IHandleMessages<MessageFailureResolvedByRetry>,
    IHandleMessages<MessageFailureResolvedManually>,
    IHandleMessages<MessageEditedAndRetried>
{
    /// <remarks>A re-sent <c>MessageFailed</c> has the same time of failure, a new failure of the same message a later one.</remarks>
    public Task Handle(MessageFailed message, IMessageHandlerContext context)
    {
        var notification = notifications.Create(message);
        return notifier.NotifyIfChanged(context, notification, message.FailedMessageId,
            (tracker, ct) => tracker.MessageFailed(message.FailedMessageId, notification.OccurredAt, new FailedMessageOrigin(notification.EndpointName, notification.MessageType), ct));
    }

    public Task Handle(MessageFailureResolvedByRetry message, IMessageHandlerContext context) => Lifecycle(context, notifications.Create(message));

    public Task Handle(MessageFailureResolvedManually message, IMessageHandlerContext context) => Lifecycle(context, notifications.Create(message));

    public Task Handle(MessageEditedAndRetried message, IMessageHandlerContext context) => Lifecycle(context, notifications.Create(message));

    /// <remarks>These events carry no timestamp, so a re-send is recognized by the last notified event type.</remarks>
    Task Lifecycle(IMessageHandlerContext context, Notification notification) =>
        notifier.NotifyIfChanged(context, notification, notification.FailedMessageId,
            async (tracker, ct) => await tracker.FailedMessageEvent(notification.FailedMessageId!, notification.EventType, ct).ConfigureAwait(false) is not null);
}
