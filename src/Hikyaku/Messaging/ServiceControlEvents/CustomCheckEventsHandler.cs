using Hikyaku.Delivery;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>A custom check failing or succeeding.</summary>
sealed class CustomCheckEventsHandler(NotificationFactory notifications, StateChangeNotifier notifier) :
    IHandleMessages<CustomCheckFailed>,
    IHandleMessages<CustomCheckSucceeded>
{
    public Task Handle(CustomCheckFailed message, IMessageHandlerContext context) => Process(context, notifications.Create(message));

    public Task Handle(CustomCheckSucceeded message, IMessageHandlerContext context) => Process(context, notifications.Create(message));

    Task Process(IMessageHandlerContext context, Notification notification) =>
        notifier.NotifyIfChanged(context, notification, notification.CustomCheckId,
            (tracker, ct) => tracker.CustomCheckEvent(notification.CustomCheckId, notification.HostId, notification.EventType, notification.OccurredAt, ct));
}
