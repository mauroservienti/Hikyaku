using System.Diagnostics;
using System.Security.Cryptography;
using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Delivery.Payload;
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
    DestinationSecrets secrets,
    IHttpClientFactory httpClients,
    OutboundOptions outbound,
    HikyakuSettings settings,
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

        if (!TryPrepare(destination, out var target, out var category))
        {
            LogBlocked(logger, notification.NotificationId, destination.Id, category);
            await Record(db, message, DeliveryOutcome.Blocked, attempt, errorCategory: category, context.CancellationToken).ConfigureAwait(false);
            return;
        }

        var body = PayloadRenderer.Render(notification, new PayloadOptions(destination.IncludeExceptionText, settings.ServicePulseUrl));
        HttpRequestMessage request;
        try
        {
            request = DeliveryRequest.Create(target, notification.NotificationId, body, timeProvider.GetUtcNow());
        }
        catch (InvalidDestinationException)
        {
            LogBlocked(logger, notification.NotificationId, destination.Id, "ReservedHeader");
            await Record(db, message, DeliveryOutcome.Blocked, attempt, errorCategory: "ReservedHeader", context.CancellationToken).ConfigureAwait(false);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        using (request)
        {
            HttpResponseMessage response;
            try
            {
                // The body is never read: only the status and headers matter (section 5.5)
                response = await httpClients.CreateClient(OutboundHttp.ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.CancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.InnerException is OutboundRequestBlockedException)
            {
                LogBlocked(logger, notification.NotificationId, destination.Id, "SsrfGuard");
                await Record(db, message, DeliveryOutcome.Blocked, attempt, errorCategory: "SsrfGuard", context.CancellationToken, duration: Elapsed(started)).ConfigureAwait(false);
                return;
            }
            catch (HttpRequestException exception)
            {
                // The exception message can name the host, so only the error kind is kept (section 5.4)
                throw new DeliveryRetryException($"Delivery to destination {destination.Id} failed: {exception.HttpRequestError}", httpStatus: null, retryAfter: null);
            }
            catch (TaskCanceledException) when (!context.CancellationToken.IsCancellationRequested)
            {
                throw new DeliveryRetryException($"Delivery to destination {destination.Id} timed out after {outbound.Timeout.TotalSeconds:0}s", httpStatus: null, retryAfter: null);
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                switch (DeliveryPolicy.Classify(response.StatusCode))
                {
                    case ResponseClass.Delivered:
                        await Record(db, message, DeliveryOutcome.Delivered, attempt, errorCategory: null, context.CancellationToken, status, Elapsed(started)).ConfigureAwait(false);
                        LogDelivered(logger, notification.NotificationId, destination.Id, status);
                        return;
                    case ResponseClass.Rejected:
                        await Record(db, message, DeliveryOutcome.Rejected, attempt, errorCategory: status < 400 ? "Redirect" : "ClientError", context.CancellationToken, status, Elapsed(started)).ConfigureAwait(false);
                        LogRejected(logger, notification.NotificationId, destination.Id, status);
                        return;
                    default:
                        throw new DeliveryRetryException(
                            $"Destination {destination.Id} answered {status}",
                            status,
                            DeliveryPolicy.RetryAfter(response.Headers.RetryAfter, timeProvider.GetUtcNow()));
                }
            }
        }
    }

    bool TryPrepare(Destination destination, out DeliveryTarget target, out string category)
    {
        target = null!;
        try
        {
            if (!Uri.TryCreate(secrets.Unprotect(destination.EncryptedUrl), UriKind.Absolute, out var url)
                || OutboundHttp.Validate(url, destination.Type == DestinationType.Zapier, outbound) is not null)
            {
                category = "InvalidUrl";
                return false;
            }

            var signingSecret = destination.EncryptedSigningSecret is null ? null : secrets.Unprotect(destination.EncryptedSigningSecret);
            target = new DeliveryTarget(url, signingSecret, secrets.UnprotectHeaders(destination.EncryptedHeaders));
            category = "";
            return true;
        }
        catch (CryptographicException)
        {
            // The key ring doesn't hold the key these secrets were encrypted with (section 5.4)
            category = "DecryptionFailed";
            return false;
        }
    }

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

    static int Elapsed(long started) => (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} delivered to destination {DestinationId}: {HttpStatus}")]
    static partial void LogDelivered(ILogger logger, Guid notificationId, Guid destinationId, int httpStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Destination {DestinationId} rejected notification {NotificationId}: {HttpStatus}")]
    static partial void LogRejected(ILogger logger, Guid notificationId, Guid destinationId, int httpStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} not sent to destination {DestinationId}: {Reason}")]
    static partial void LogBlocked(ILogger logger, Guid notificationId, Guid destinationId, string reason);
}
