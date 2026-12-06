using Hikyaku.Delivery;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Messaging;

/// <summary>
/// Delivers one notification to one destination, see docs/design.md sections 3.4 and 5.5. Nothing is written before
/// the HTTP call, so the transaction holds no locks while waiting on the destination. The outcome is written after
/// it and commits with the outbox record. Retryable failures throw <see cref="DeliveryRetryException"/>, which
/// <see cref="DeliveryRecoverability"/> schedules.
/// </summary>
sealed partial class ForwardNotificationHandler(
    HandlerStorage storage,
    DestinationSender sender,
    OutboundOptions outbound,
    TimeProvider timeProvider,
    ILogger<ForwardNotificationHandler> logger) : IHandleMessages<ForwardNotification>
{
    public async Task Handle(ForwardNotification message, IMessageHandlerContext context)
    {
        await using var db = storage.CreateDbContext(context);
        var notification = message.Notification;
        var attempt = Attempt(context);

        // The fan-out already skips disabled destinations, but this message may have waited in the queue or for a
        // delayed retry since then. Check again, so disabling or deleting a destination stops its queued deliveries.
        var destination = await db.Destinations.AsNoTracking().SingleOrDefaultAsync(d => d.Id == message.DestinationId, context.CancellationToken).ConfigureAwait(false);
        if (destination is not { Enabled: true })
        {
            await Record(db, message, DeliveryOutcome.Skipped, attempt, errorCategory: destination is null ? "DestinationDeleted" : "DestinationDisabled", context.CancellationToken).ConfigureAwait(false);
            return;
        }

        var result = await sender.Send(destination, notification, context.CancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case SendOutcome.Delivered:
                await Record(db, message, DeliveryOutcome.Delivered, attempt, errorCategory: null, context.CancellationToken, result.HttpStatus, result.DurationMs).ConfigureAwait(false);
                LogDelivered(logger, notification.NotificationId, destination.Id, result.HttpStatus ?? 0);
                return;
            case SendOutcome.Rejected:
                await Record(db, message, DeliveryOutcome.Rejected, attempt, result.ErrorCategory, context.CancellationToken, result.HttpStatus, result.DurationMs).ConfigureAwait(false);
                LogRejected(logger, notification.NotificationId, destination.Id, result.HttpStatus ?? 0);
                return;
            case SendOutcome.Blocked:
                LogBlocked(logger, notification.NotificationId, destination.Id, result.ErrorCategory ?? "");
                await Record(db, message, DeliveryOutcome.Blocked, attempt, result.ErrorCategory, context.CancellationToken, duration: result.DurationMs).ConfigureAwait(false);
                return;
            default:
                throw new DeliveryRetryException(Describe(destination.Id, result), result.HttpStatus, result.RetryAfter);
        }
    }

    string Describe(Guid destinationId, SendResult result) => result switch
    {
        { HttpStatus: { } status } => $"Destination {destinationId} answered {status}",
        { ErrorCategory: "Timeout" } => $"Delivery to destination {destinationId} timed out after {outbound.Timeout.TotalSeconds:0}s",
        _ => $"Delivery to destination {destinationId} failed: {result.ErrorCategory}",
    };

    async Task Record(HikyakuDbContext db, ForwardNotification message, DeliveryOutcome outcome, int attempt, string? errorCategory, CancellationToken cancellationToken, int? httpStatus = null, int? duration = null)
    {
        db.DeliveryLog.Add(new DeliveryLogEntry
        {
            NotificationId = message.Notification.NotificationId,
            DestinationId = message.DestinationId,
            EventType = message.Notification.EventType,
            Outcome = outcome,
            Attempt = attempt,
            HttpStatus = httpStatus,
            DurationMs = duration,
            ErrorCategory = errorCategory,
            RecordedAt = timeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Attempts are counted in delayed retries: deliveries get no immediate retries.</summary>
    static int Attempt(IMessageHandlerContext context) =>
        context.MessageHeaders.TryGetValue(Headers.DelayedRetries, out var retries) && int.TryParse(retries, out var count) ? count + 1 : 1;

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} delivered to destination {DestinationId}: {HttpStatus}")]
    static partial void LogDelivered(ILogger logger, Guid notificationId, Guid destinationId, int httpStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Destination {DestinationId} rejected notification {NotificationId}: {HttpStatus}")]
    static partial void LogRejected(ILogger logger, Guid notificationId, Guid destinationId, int httpStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} not sent to destination {DestinationId}: {Reason}")]
    static partial void LogBlocked(ILogger logger, Guid notificationId, Guid destinationId, string reason);
}
