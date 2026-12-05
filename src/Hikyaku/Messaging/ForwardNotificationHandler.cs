namespace Hikyaku.Messaging;

/// <summary>
/// Placeholder until HTTP delivery lands later in this milestone: logs what would be delivered.
/// </summary>
sealed partial class ForwardNotificationHandler(ILogger<ForwardNotificationHandler> logger) : IHandleMessages<ForwardNotification>
{
    public Task Handle(ForwardNotification message, IMessageHandlerContext context)
    {
        LogPending(logger, message.Notification.EventType, message.Notification.NotificationId, message.DestinationId);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventType} notification {NotificationId} for destination {DestinationId}: delivery isn't implemented yet")]
    static partial void LogPending(ILogger logger, string eventType, Guid notificationId, Guid destinationId);
}
