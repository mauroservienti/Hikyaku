using Hikyaku.Delivery;
using Hikyaku.Messaging.ServiceControlEvents;

namespace Hikyaku.Messaging;

/// <summary>Notifies ServiceControl not answering, and answering again after that, see docs/design.md section 3.7.</summary>
sealed class ServiceControlReachabilityHandler(StateChangeNotifier notifier) : IHandleMessages<ServiceControlReachabilityChanged>
{
    public Task Handle(ServiceControlReachabilityChanged message, IMessageHandlerContext context)
    {
        var notification = message.Reachable
            ? NotificationFactory.ServiceControlRestored(message.ServiceControlUrl, message.At)
            : NotificationFactory.ServiceControlUnreachable(message.ServiceControlUrl, message.At);

        return notifier.NotifyIfChanged(context, notification, "ServiceControl",
            (tracker, ct) => tracker.ServiceControlEvent(notification.EventType, isRecovery: message.Reachable, notification.OccurredAt, ct));
    }
}
