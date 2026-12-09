using Hikyaku.Storage.Entities;

namespace Hikyaku.Messaging.RateLimiting;

/// <summary>What the rate limit decides for one delivery, see docs/design.md section 3.5.</summary>
enum RateLimitDecision
{
    /// <summary>A token was available: send now.</summary>
    Send,

    /// <summary>Throttle mode: send at the next free slot, after <see cref="TokenBucket.Take"/>'s delay.</summary>
    Delay,

    /// <summary>Don't send; the count travels with the next delivery that goes out.</summary>
    Suppress,
}

/// <summary>
/// The token bucket of docs/design.md section 3.5: capacity <see cref="RateLimit.Count"/>, refilled at that many
/// tokens per <see cref="RateLimit.Window"/>, so it allows a burst of the whole count and then an even rate. In
/// throttle mode tokens go negative: the deficit is the backlog of deliveries waiting for their slot.
/// </summary>
static class TokenBucket
{
    /// <summary>The bucket after <paramref name="elapsed"/>, never above its capacity.</summary>
    public static double Refill(double tokens, TimeSpan elapsed, RateLimit limit)
    {
        ArgumentNullException.ThrowIfNull(limit);

        return elapsed <= TimeSpan.Zero ? Math.Min(tokens, limit.Count) : Math.Min(limit.Count, tokens + (elapsed / limit.Window * limit.Count));
    }

    /// <summary>Takes a token for one delivery, when the limit allows it.</summary>
    /// <param name="tokens">The refilled bucket; updated when a token is taken.</param>
    /// <param name="delay">For <see cref="RateLimitDecision.Delay"/>: how long until the delivery's slot.</param>
    public static RateLimitDecision Take(ref double tokens, RateLimit limit, out TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(limit);

        delay = TimeSpan.Zero;
        if (tokens >= 1)
        {
            tokens--;
            return RateLimitDecision.Send;
        }

        if (limit.Mode != RateLimitMode.Throttle)
        {
            return RateLimitDecision.Suppress;
        }

        // The slot is when the bucket will be back to one token, after the deliveries already waiting
        var slot = (1 - tokens) / limit.Count * limit.Window;
        if (slot > (limit.MaxDelay ?? TimeSpan.Zero))
        {
            return RateLimitDecision.Suppress;
        }

        tokens--;
        delay = slot;
        return RateLimitDecision.Delay;
    }

    /// <summary>How long until the bucket is full again, and the destination is idle.</summary>
    public static TimeSpan UntilFull(double tokens, RateLimit limit)
    {
        ArgumentNullException.ThrowIfNull(limit);

        return tokens >= limit.Count ? TimeSpan.Zero : (limit.Count - tokens) / limit.Count * limit.Window;
    }
}
