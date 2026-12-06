using System.Diagnostics;
using System.Security.Cryptography;
using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Delivery.Payload;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Messaging;

/// <summary>What happened when a notification was sent to a destination.</summary>
enum SendOutcome
{
    Delivered,
    Rejected,
    Blocked,

    /// <summary>Worth retrying: the destination failed or couldn't be reached.</summary>
    Failed,
}

/// <param name="ErrorCategory">A short, fixed description, never the exception message, which can name the host.</param>
/// <param name="RetryAfter">The destination's <c>Retry-After</c>, for failures.</param>
sealed record SendResult(SendOutcome Outcome, string? ErrorCategory = null, int? HttpStatus = null, int? DurationMs = null, TimeSpan? RetryAfter = null);

/// <summary>
/// Sends one notification to one destination through the guarded client, see docs/design.md sections 5.5 and 5.9.
/// Deliveries and test notifications both use it, so a test goes out exactly as a real notification would.
/// </summary>
sealed class DestinationSender(
    DestinationSecrets secrets,
    IHttpClientFactory httpClients,
    OutboundOptions outbound,
    HikyakuSettings settings,
    TimeProvider timeProvider)
{
    public async Task<SendResult> Send(Destination destination, Notification notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(notification);

        if (!TryPrepare(destination, out var target, out var category))
        {
            return new SendResult(SendOutcome.Blocked, category);
        }

        var body = PayloadRenderer.Render(notification, new PayloadOptions(destination.IncludeExceptionText, settings.ServicePulseUrl));
        HttpRequestMessage request;
        try
        {
            request = DeliveryRequest.Create(target, notification.NotificationId, body, timeProvider.GetUtcNow());
        }
        catch (InvalidDestinationException)
        {
            return new SendResult(SendOutcome.Blocked, "ReservedHeader");
        }

        var started = Stopwatch.GetTimestamp();
        using (request)
        {
            HttpResponseMessage response;
            try
            {
                // The body is never read: only the status and headers matter (section 5.5)
                response = await httpClients.CreateClient(OutboundHttp.ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.InnerException is OutboundRequestBlockedException)
            {
                return new SendResult(SendOutcome.Blocked, "SsrfGuard", DurationMs: Elapsed(started));
            }
            catch (HttpRequestException exception)
            {
                // The exception message can name the host, so only the error kind is kept (section 5.4)
                return new SendResult(SendOutcome.Failed, exception.HttpRequestError.ToString(), DurationMs: Elapsed(started));
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new SendResult(SendOutcome.Failed, "Timeout", DurationMs: Elapsed(started));
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                return DeliveryPolicy.Classify(response.StatusCode) switch
                {
                    ResponseClass.Delivered => new SendResult(SendOutcome.Delivered, null, status, Elapsed(started)),
                    ResponseClass.Rejected => new SendResult(SendOutcome.Rejected, status < 400 ? "Redirect" : "ClientError", status, Elapsed(started)),
                    _ => new SendResult(SendOutcome.Failed, "ServerError", status, Elapsed(started), DeliveryPolicy.RetryAfter(response.Headers.RetryAfter, timeProvider.GetUtcNow())),
                };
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

    static int Elapsed(long started) => (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
