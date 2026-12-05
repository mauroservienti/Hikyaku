using System.Net;
using System.Net.Http.Headers;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class DeliveryPolicyTests
{
    [TestCase(200, ResponseClass.Delivered)]
    [TestCase(204, ResponseClass.Delivered)]
    [TestCase(301, ResponseClass.Rejected)]
    [TestCase(302, ResponseClass.Rejected)]
    [TestCase(400, ResponseClass.Rejected)]
    [TestCase(401, ResponseClass.Rejected)]
    [TestCase(404, ResponseClass.Rejected)]
    [TestCase(408, ResponseClass.Retry)]
    [TestCase(410, ResponseClass.Rejected)]
    [TestCase(429, ResponseClass.Retry)]
    [TestCase(500, ResponseClass.Retry)]
    [TestCase(503, ResponseClass.Retry)]
    public void Classifies_status_codes(int status, ResponseClass expected) =>
        Assert.That(DeliveryPolicy.Classify((HttpStatusCode)status), Is.EqualTo(expected));

    [Test]
    public void Reads_retry_after()
    {
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(DeliveryPolicy.RetryAfter(new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)), now), Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(DeliveryPolicy.RetryAfter(new RetryConditionHeaderValue(now.AddMinutes(2)), now), Is.EqualTo(TimeSpan.FromMinutes(2)));
            Assert.That(DeliveryPolicy.RetryAfter(new RetryConditionHeaderValue(now.AddMinutes(-2)), now), Is.Null);
            Assert.That(DeliveryPolicy.RetryAfter(null, now), Is.Null);
        }
    }

    [Test]
    public void Follows_the_schedule_then_gives_up()
    {
        var delays = Enumerable.Range(0, 6).Select(n => DeliveryPolicy.NextRetry(n, retryAfter: null)).ToArray();

        Assert.That(delays, Is.EqualTo(new TimeSpan?[]
        {
            TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), null,
        }));
    }

    [Test]
    public void Honours_retry_after_up_to_an_hour()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(DeliveryPolicy.NextRetry(0, TimeSpan.FromMinutes(3)), Is.EqualTo(TimeSpan.FromMinutes(3)));
            Assert.That(DeliveryPolicy.NextRetry(0, TimeSpan.FromDays(1)), Is.EqualTo(TimeSpan.FromHours(1)));
            Assert.That(DeliveryPolicy.NextRetry(5, TimeSpan.FromMinutes(3)), Is.Null);
        }
    }
}
