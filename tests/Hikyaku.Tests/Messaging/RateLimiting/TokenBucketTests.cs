using Hikyaku.Messaging.RateLimiting;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.Tests.Messaging.RateLimiting;

public class TokenBucketTests
{
    static readonly RateLimit Throttle = new(3, TimeSpan.FromMinutes(3), RateLimitMode.Throttle, TimeSpan.FromMinutes(5));
    static readonly RateLimit Suppress = Throttle with { Mode = RateLimitMode.Suppress, MaxDelay = null };

    [Test]
    public void Sends_a_burst_of_the_whole_count_then_spaces_the_rest_one_window_share_apart()
    {
        double tokens = Throttle.Count;

        var decisions = Enumerable.Range(0, 6).Select(_ => (TokenBucket.Take(ref tokens, Throttle, out var delay), delay)).ToList();

        Assert.That(decisions, Is.EqualTo(new[]
        {
            (RateLimitDecision.Send, TimeSpan.Zero),
            (RateLimitDecision.Send, TimeSpan.Zero),
            (RateLimitDecision.Send, TimeSpan.Zero),
            (RateLimitDecision.Delay, TimeSpan.FromMinutes(1)),
            (RateLimitDecision.Delay, TimeSpan.FromMinutes(2)),
            (RateLimitDecision.Delay, TimeSpan.FromMinutes(3)),
        }));
    }

    [Test]
    public void Suppresses_a_throttled_delivery_whose_slot_is_beyond_the_maximum_delay()
    {
        double tokens = -4;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(TokenBucket.Take(ref tokens, Throttle, out _), Is.EqualTo(RateLimitDecision.Delay), "slot in 5 minutes");
            Assert.That(TokenBucket.Take(ref tokens, Throttle, out _), Is.EqualTo(RateLimitDecision.Suppress), "slot in 6 minutes");
            Assert.That(tokens, Is.EqualTo(-5), "a suppressed delivery takes no token");
        }
    }

    [Test]
    public void Suppresses_over_the_limit_in_suppress_mode()
    {
        double tokens = 1;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(TokenBucket.Take(ref tokens, Suppress, out _), Is.EqualTo(RateLimitDecision.Send));
            Assert.That(TokenBucket.Take(ref tokens, Suppress, out _), Is.EqualTo(RateLimitDecision.Suppress));
            Assert.That(tokens, Is.Zero);
        }
    }

    [Test]
    public void Refills_at_the_count_per_window_up_to_the_count()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(TokenBucket.Refill(0, TimeSpan.FromMinutes(1), Throttle), Is.EqualTo(1));
            Assert.That(TokenBucket.Refill(-2, TimeSpan.FromMinutes(3), Throttle), Is.EqualTo(1));
            Assert.That(TokenBucket.Refill(2, TimeSpan.FromHours(1), Throttle), Is.EqualTo(3));
            Assert.That(TokenBucket.Refill(2, TimeSpan.FromMinutes(-1), Throttle), Is.EqualTo(2), "a clock going back adds nothing");
            Assert.That(TokenBucket.Refill(10, TimeSpan.Zero, Throttle), Is.EqualTo(3), "a lowered count caps the bucket");
        }
    }

    [Test]
    public void Tells_when_the_bucket_is_full_again()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(TokenBucket.UntilFull(3, Throttle), Is.EqualTo(TimeSpan.Zero));
            Assert.That(TokenBucket.UntilFull(0, Throttle), Is.EqualTo(TimeSpan.FromMinutes(3)));
            Assert.That(TokenBucket.UntilFull(-3, Throttle), Is.EqualTo(TimeSpan.FromMinutes(6)));
        }
    }
}
