using Hikyaku.Delivery;
using ServiceControl.Contracts;

namespace Hikyaku.Messaging.ServiceControlEvents;

/// <summary>Failed messages being archived or restored from the archive, in batches.</summary>
sealed class ArchiveEventsHandler(NotificationFactory notifications, StateChangeNotifier notifier) :
    IHandleMessages<FailedMessagesArchived>,
    IHandleMessages<FailedMessagesUnArchived>
{
    public Task Handle(FailedMessagesArchived message, IMessageHandlerContext context) =>
        notifier.NotifyIfAnyChanged(context, notifications.Create(message), message.FailedMessagesIds ?? []);

    public Task Handle(FailedMessagesUnArchived message, IMessageHandlerContext context) =>
        notifier.NotifyIfAnyChanged(context, notifications.Create(message), message.FailedMessagesIds ?? []);
}
