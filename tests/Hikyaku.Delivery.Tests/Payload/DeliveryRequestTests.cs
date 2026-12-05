using System.Security.Cryptography;
using System.Text;
using Hikyaku.Delivery.Payload;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests.Payload;

public class DeliveryRequestTests
{
    static readonly Guid NotificationId = Guid.NewGuid();
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_796_000_000);
    static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"eventType":"MessageFailed"}""");

    [Test]
    public void Posts_json_with_an_idempotency_key()
    {
        using var request = DeliveryRequest.Create(new DeliveryTarget(new Uri("https://example.com/hook"), null, new Dictionary<string, string>()), NotificationId, Body, Now);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
            Assert.That(request.Headers.GetValues("Idempotency-Key").Single(), Is.EqualTo(NotificationId.ToString()));
            Assert.That(request.Headers.Contains("X-Hikyaku-Signature"), Is.False);
        }
    }

    [Test]
    public void Signs_the_timestamp_and_body_when_a_secret_is_set()
    {
        using var request = DeliveryRequest.Create(new DeliveryTarget(new Uri("https://example.com/hook"), "s3cret", new Dictionary<string, string>()), NotificationId, Body, Now);

        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("s3cret"), Encoding.UTF8.GetBytes("1796000000." + Encoding.UTF8.GetString(Body))));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(request.Headers.GetValues("X-Hikyaku-Timestamp").Single(), Is.EqualTo("1796000000"));
            Assert.That(request.Headers.GetValues("X-Hikyaku-Signature").Single(), Is.EqualTo($"v1={expected}"));
        }
    }

    [Test]
    public void Adds_static_headers()
    {
        using var request = DeliveryRequest.Create(new DeliveryTarget(new Uri("https://example.com/hook"), null, new Dictionary<string, string> { ["Authorization"] = "Bearer token" }), NotificationId, Body, Now);

        Assert.That(request.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer token"));
    }

    [TestCase("Idempotency-Key")]
    [TestCase("x-hikyaku-signature")]
    [TestCase("Host")]
    public void Refuses_static_headers_that_override_reserved_ones(string header) =>
        Assert.Throws<InvalidDestinationException>(() =>
            DeliveryRequest.Create(new DeliveryTarget(new Uri("https://example.com/hook"), null, new Dictionary<string, string> { [header] = "x" }), NotificationId, Body, Now));
}
