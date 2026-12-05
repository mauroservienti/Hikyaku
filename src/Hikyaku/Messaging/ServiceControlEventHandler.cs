using ServiceControl.Contracts;

namespace Hikyaku.Messaging;

/// <summary>
/// Receives every ServiceControl integration event. For now it only logs them; normalization and fan-out come next
/// (docs/design.md section 3).
/// </summary>
sealed partial class ServiceControlEventHandler(ILogger<ServiceControlEventHandler> logger) :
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
    public Task Handle(MessageFailed message, IMessageHandlerContext context) =>
        Received(nameof(MessageFailed), message.FailedMessageId);

    public Task Handle(HeartbeatStopped message, IMessageHandlerContext context) =>
        Received(nameof(HeartbeatStopped), $"{message.EndpointName}@{message.Host}");

    public Task Handle(HeartbeatRestored message, IMessageHandlerContext context) =>
        Received(nameof(HeartbeatRestored), $"{message.EndpointName}@{message.Host}");

    public Task Handle(CustomCheckFailed message, IMessageHandlerContext context) =>
        Received(nameof(CustomCheckFailed), $"{message.CustomCheckId}@{message.EndpointName}");

    public Task Handle(CustomCheckSucceeded message, IMessageHandlerContext context) =>
        Received(nameof(CustomCheckSucceeded), $"{message.CustomCheckId}@{message.EndpointName}");

    public Task Handle(FailedMessagesArchived message, IMessageHandlerContext context) =>
        Received(nameof(FailedMessagesArchived), $"{message.FailedMessagesIds?.Length ?? 0} messages");

    public Task Handle(FailedMessagesUnArchived message, IMessageHandlerContext context) =>
        Received(nameof(FailedMessagesUnArchived), $"{message.FailedMessagesIds?.Length ?? 0} messages");

    public Task Handle(MessageFailureResolvedByRetry message, IMessageHandlerContext context) =>
        Received(nameof(MessageFailureResolvedByRetry), message.FailedMessageId);

    public Task Handle(MessageFailureResolvedManually message, IMessageHandlerContext context) =>
        Received(nameof(MessageFailureResolvedManually), message.FailedMessageId);

    public Task Handle(MessageEditedAndRetried message, IMessageHandlerContext context) =>
        Received(nameof(MessageEditedAndRetried), message.FailedMessageId);

    Task Received(string eventType, string? subject)
    {
        LogReceived(logger, eventType, subject);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Received {EventType} for {Subject}")]
    static partial void LogReceived(ILogger logger, string eventType, string? subject);
}
