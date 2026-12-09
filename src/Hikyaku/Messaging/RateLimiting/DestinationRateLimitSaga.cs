using Hikyaku.Delivery;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Messaging.RateLimiting;

/// <summary>
/// Decides when each delivery to a rate-limited destination goes out, or whether it's suppressed, see
/// docs/design.md section 3.5. One instance per destination: SQL Persistence locks its row while a request is
/// handled, so the destination's requests are taken one at a time and the limit is exact. It never calls the
/// destination: it sends a <see cref="ForwardNotification"/>, now or delayed to the delivery's slot.
/// </summary>
sealed partial class DestinationRateLimitSaga(HandlerStorage storage, TimeProvider timeProvider, ILogger<DestinationRateLimitSaga> logger)
    : Saga<DestinationRateLimitSaga.State>,
        IAmStartedByMessages<RequestDelivery>,
        IHandleTimeouts<DestinationRateLimitSaga.IdleCheck>
{
    protected override void ConfigureHowToFindSaga(SagaPropertyMapper<State> mapper) =>
        mapper.MapSaga(saga => saga.DestinationId).ToMessage<RequestDelivery>(message => message.DestinationId);

    public async Task Handle(RequestDelivery message, IMessageHandlerContext context)
    {
        var limit = message.RateLimit;
        var now = timeProvider.GetUtcNow();
        var tokens = Refill(limit, now);
        var notification = message.Notification;

        switch (TokenBucket.Take(ref tokens, limit, out var delay))
        {
            case RateLimitDecision.Send:
                await Forward(context, message, new SendOptions()).ConfigureAwait(false);
                break;
            case RateLimitDecision.Delay:
                var options = new SendOptions();
                options.DelayDeliveryWith(delay);
                await Forward(context, message, options).ConfigureAwait(false);
                await Record(context, message, DeliveryOutcome.Throttled, scheduledFor: now + delay).ConfigureAwait(false);
                LogThrottled(logger, notification.NotificationId, message.DestinationId, now + delay);
                break;
            default:
                Data.SuppressedCount++;
                await Record(context, message, DeliveryOutcome.Suppressed, scheduledFor: null).ConfigureAwait(false);
                LogSuppressed(logger, notification.NotificationId, message.DestinationId);
                break;
        }

        Data.Tokens = tokens;
        Data.UpdatedAt = now;
        Data.RateLimit = limit;

        if (Data.IdleCheckAt is null)
        {
            await ScheduleIdleCheck(context, now).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Completes the saga once the bucket is full again: a full bucket is the same state as a new saga, so nothing is
    /// lost, and no cleanup job is needed. A suppressed count that no delivery has carried yet keeps the saga.
    /// </summary>
    public async Task Timeout(IdleCheck state, IMessageHandlerContext context)
    {
        Data.IdleCheckAt = null;
        if (Data.RateLimit is not { } limit)
        {
            MarkAsComplete();
            return;
        }

        var now = timeProvider.GetUtcNow();
        Data.Tokens = Refill(limit, now);
        Data.UpdatedAt = now;

        if (TokenBucket.UntilFull(Data.Tokens, limit) > TimeSpan.Zero)
        {
            await ScheduleIdleCheck(context, now).ConfigureAwait(false);
        }
        else if (Data.SuppressedCount == 0)
        {
            MarkAsComplete();
        }
    }

    /// <summary>The bucket now, under the request's limit: a changed limit applies from the next request on.</summary>
    double Refill(RateLimit limit, DateTimeOffset now) =>
        Data.UpdatedAt == default ? limit.Count : TokenBucket.Refill(Data.Tokens, now - Data.UpdatedAt, limit);

    async Task ScheduleIdleCheck(IMessageHandlerContext context, DateTimeOffset now)
    {
        var due = now + TokenBucket.UntilFull(Data.Tokens, Data.RateLimit!);
        Data.IdleCheckAt = due;
        await RequestTimeout<IdleCheck>(context, due).ConfigureAwait(false);
    }

    /// <summary>The next delivery that goes out carries the deliveries suppressed before it.</summary>
    async Task Forward(IMessageHandlerContext context, RequestDelivery message, SendOptions options)
    {
        var notification = message.Notification;
        if (Data.SuppressedCount > 0)
        {
            notification = notification with { SuppressedCount = Data.SuppressedCount };
            Data.SuppressedCount = 0;
        }

        options.RouteToThisEndpoint();
        await context.Send(new ForwardNotification { DestinationId = message.DestinationId, Notification = notification }, options).ConfigureAwait(false);
    }

    async Task Record(IMessageHandlerContext context, RequestDelivery message, DeliveryOutcome outcome, DateTimeOffset? scheduledFor)
    {
        await using var db = storage.CreateDbContext(context);
        db.DeliveryLog.Add(new DeliveryLogEntry
        {
            NotificationId = message.Notification.NotificationId,
            DestinationId = message.DestinationId,
            EventType = message.Notification.EventType,
            Outcome = outcome,
            Attempt = 1,
            ScheduledFor = scheduledFor,
            RecordedAt = timeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} to destination {DestinationId} is throttled until {ScheduledFor}")]
    static partial void LogThrottled(ILogger logger, Guid notificationId, Guid destinationId, DateTimeOffset scheduledFor);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} to destination {DestinationId} is suppressed by its rate limit")]
    static partial void LogSuppressed(ILogger logger, Guid notificationId, Guid destinationId);

    /// <summary>The bucket, see <see cref="TokenBucket"/>.</summary>
    public sealed class State : ContainSagaData
    {
        public Guid DestinationId { get; set; }

        public double Tokens { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        /// <summary>Deliveries suppressed since the last one that went out.</summary>
        public int SuppressedCount { get; set; }

        /// <summary>The limit of the latest request.</summary>
        public RateLimit? RateLimit { get; set; }

        /// <summary>When the pending idle check fires, or null when none is pending.</summary>
        public DateTimeOffset? IdleCheckAt { get; set; }
    }

    public sealed class IdleCheck;
}
