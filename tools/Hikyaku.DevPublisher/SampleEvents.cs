using ServiceControl.Contracts;

namespace Hikyaku.DevPublisher;

/// <summary>
/// Realistic sample events, shaped like the ones ServiceControl publishes.
/// </summary>
static class SampleEvents
{
    public static IReadOnlyDictionary<string, Func<object>> All { get; } = new Dictionary<string, Func<object>>(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(MessageFailed)] = MessageFailed,
        [nameof(HeartbeatStopped)] = () => new HeartbeatStopped
        {
            EndpointName = "Sales",
            Host = "sales-01",
            HostId = HostId,
            LastReceivedAt = DateTime.UtcNow.AddMinutes(-2),
            DetectedAt = DateTime.UtcNow,
        },
        [nameof(HeartbeatRestored)] = () => new HeartbeatRestored
        {
            EndpointName = "Sales",
            Host = "sales-01",
            HostId = HostId,
            RestoredAt = DateTime.UtcNow,
        },
        [nameof(CustomCheckFailed)] = () => new CustomCheckFailed
        {
            CustomCheckId = "Payment gateway reachable",
            Category = "Connectivity",
            FailureReason = "Timed out after 5 seconds",
            EndpointName = "Billing",
            Host = "billing-01",
            HostId = HostId,
            FailedAt = DateTime.UtcNow,
        },
        [nameof(CustomCheckSucceeded)] = () => new CustomCheckSucceeded
        {
            CustomCheckId = "Payment gateway reachable",
            Category = "Connectivity",
            EndpointName = "Billing",
            Host = "billing-01",
            HostId = HostId,
            SucceededAt = DateTime.UtcNow,
        },
        [nameof(FailedMessagesArchived)] = () => new FailedMessagesArchived { FailedMessagesIds = [FailedMessageId, Guid.NewGuid().ToString()] },
        [nameof(FailedMessagesUnArchived)] = () => new FailedMessagesUnArchived { FailedMessagesIds = [FailedMessageId] },
        [nameof(MessageFailureResolvedByRetry)] = () => new MessageFailureResolvedByRetry { FailedMessageId = FailedMessageId, AlternativeFailedMessageIds = [] },
        [nameof(MessageFailureResolvedManually)] = () => new MessageFailureResolvedManually { FailedMessageId = FailedMessageId },
        [nameof(MessageEditedAndRetried)] = () => new MessageEditedAndRetried { FailedMessageId = FailedMessageId },
    };

    // A stable failed message ID, so lifecycle events refer to the same failure
    const string FailedMessageId = "6e0d8b56-6b1c-4c7f-9a1a-2f4c8e3f9b10";
    static readonly Guid HostId = Guid.Parse("0c9a3e47-58a4-4f7e-9a39-6d5d2b1e7f21");

    static MessageFailed MessageFailed() => new()
    {
        FailedMessageId = FailedMessageId,
        MessageType = "Sales.Messages.PlaceOrder",
        NumberOfProcessingAttempts = 1,
        Status = ServiceControl.Contracts.MessageFailed.MessageStatus.Failed,
        SendingEndpoint = new ServiceControl.Contracts.MessageFailed.Endpoint { Name = "Website", Host = "web-01", HostId = HostId },
        ProcessingEndpoint = new ServiceControl.Contracts.MessageFailed.Endpoint { Name = "Sales", Host = "sales-01", HostId = HostId },
        FailureDetails = new ServiceControl.Contracts.MessageFailed.FailureInfo
        {
            AddressOfFailingEndpoint = "Sales@sales-01",
            TimeOfFailure = DateTime.UtcNow,
            Exception = new ServiceControl.Contracts.MessageFailed.FailureInfo.ExceptionInfo
            {
                ExceptionType = "System.TimeoutException",
                Message = "The database didn't respond in time.",
                Source = "Sales",
                StackTrace = "at Sales.PlaceOrderHandler.Handle(PlaceOrder message, IMessageHandlerContext context)",
            },
        },
        MessageDetails = new ServiceControl.Contracts.MessageFailed.Message
        {
            MessageId = Guid.NewGuid().ToString(),
            ContentType = "application/json",
            Headers = new Dictionary<string, string> { ["NServiceBus.EnclosedMessageTypes"] = "Sales.Messages.PlaceOrder" },
            Body = "{\"OrderId\":\"1234\"}",
        },
    };
}
