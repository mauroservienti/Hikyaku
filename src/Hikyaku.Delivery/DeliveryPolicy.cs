using System.Net;
using System.Net.Http.Headers;

namespace Hikyaku.Delivery;

public enum ResponseClass
{
    Delivered,
    Rejected,
    Retry,
}

/// <summary>
/// Classifies delivery results and schedules retries, see docs/design.md section 3.4.
/// </summary>
public static class DeliveryPolicy
{
    /// <summary>Delays between attempts; after the last one the delivery is exhausted.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetrySchedule =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromHours(1),
    ];

    /// <summary>The longest <c>Retry-After</c> honoured; longer requests wait this long.</summary>
    public static readonly TimeSpan MaximumRetryAfter = TimeSpan.FromHours(1);

    /// <remarks>Redirects aren't followed (section 5.5), so a 3xx is a rejection.</remarks>
    public static ResponseClass Classify(HttpStatusCode status) => (int)status switch
    {
        >= 200 and < 300 => ResponseClass.Delivered,
        408 or 429 or >= 500 => ResponseClass.Retry,
        _ => ResponseClass.Rejected,
    };

    /// <summary>Reads <c>Retry-After</c> as a delay from <paramref name="now"/>, or null when absent or in the past.</summary>
    public static TimeSpan? RetryAfter(RetryConditionHeaderValue? header, DateTimeOffset now)
    {
        var delay = header switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - now,
            _ => (TimeSpan?)null,
        };

        return delay > TimeSpan.Zero ? delay : null;
    }

    /// <summary>
    /// The delay before the next attempt, or null when retries are exhausted.
    /// </summary>
    /// <param name="retriesPerformed">Delayed retries already performed for this delivery.</param>
    public static TimeSpan? NextRetry(int retriesPerformed, TimeSpan? retryAfter)
    {
        if (retriesPerformed >= RetrySchedule.Count)
        {
            return null;
        }

        return retryAfter is { } requested
            ? (requested > MaximumRetryAfter ? MaximumRetryAfter : requested)
            : RetrySchedule[Math.Max(retriesPerformed, 0)];
    }
}

/// <summary>
/// A delivery attempt failed in a way that may succeed later: 408, 429, 5xx, a timeout or a connection error. The
/// message names only the status or error kind, never the URL, see docs/design.md section 5.4.
/// </summary>
public sealed class DeliveryRetryException : Exception
{
    public DeliveryRetryException()
    {
    }

    public DeliveryRetryException(string message) : base(message)
    {
    }

    public DeliveryRetryException(string message, Exception innerException) : base(message, innerException)
    {
    }

    public DeliveryRetryException(string message, int? httpStatus, TimeSpan? retryAfter) : base(message)
    {
        HttpStatus = httpStatus;
        RetryAfter = retryAfter;
    }

    public int? HttpStatus { get; }

    public TimeSpan? RetryAfter { get; }
}
