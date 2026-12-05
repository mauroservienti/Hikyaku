using Hikyaku.Delivery;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>An endpoint instance's heartbeats stopping or being restored.</summary>
sealed class HeartbeatEventsHandler(NotificationFactory notifications, StateChangeNotifier notifier) :
    IHandleMessages<HeartbeatStopped>,
    IHandleMessages<HeartbeatRestored>
{
    public Task Handle(HeartbeatStopped message, IMessageHandlerContext context) => Process(context, notifications.Create(message));

    public Task Handle(HeartbeatRestored message, IMessageHandlerContext context) => Process(context, notifications.Create(message));

    Task Process(IMessageHandlerContext context, Notification notification) =>
        notifier.NotifyIfChanged(context, notification, notification.EndpointName,
            (tracker, ct) => tracker.EndpointEvent(notification.EndpointName, notification.HostId, notification.EventType, notification.OccurredAt, ct));
}
