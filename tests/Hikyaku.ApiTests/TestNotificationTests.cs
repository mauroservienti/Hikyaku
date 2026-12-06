using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hikyaku.Delivery.Payload;
using Hikyaku.Storage;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class TestNotificationTests(DatabaseEngine engine)
{
    ApiHost host = null!;
    StubReceiver receiver = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        host = await ApiHost.Start(engine, allowLoopback: true);
        receiver = await StubReceiver.Start();
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        await receiver.DisposeAsync();
        await host.DisposeAsync();
    }

    [Test]
    public async Task Sends_a_signed_sample_marked_as_a_test()
    {
        var url = receiver.UrlFor(204, Guid.NewGuid().ToString("N"));
        var id = await CreateDestination(url, signingSecret: "signing-secret", enabled: false);

        var result = await Test(id);
        var request = receiver.RequestsTo(url).Single();
        using var payload = JsonDocument.Parse(request.Body);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("outcome").GetString(), Is.EqualTo("Delivered"));
            Assert.That(result.GetProperty("httpStatus").GetInt32(), Is.EqualTo(204));
            Assert.That(payload.RootElement.GetProperty("test").GetBoolean(), Is.True);
            Assert.That(payload.RootElement.GetProperty("notificationId").GetGuid(), Is.EqualTo(result.GetProperty("notificationId").GetGuid()));
            var timestamp = request.Headers[DeliveryRequest.TimestampHeader];
            Assert.That(request.Headers[DeliveryRequest.SignatureHeader], Is.EqualTo($"v1={DeliveryRequest.Sign("signing-secret", timestamp, Encoding.UTF8.GetBytes(request.Body))}"));
            Assert.That(await host.Use(db => db.DeliveryLog.CountAsync()), Is.Zero, "tests aren't deliveries");
        }
    }

    [Test]
    public async Task Does_not_send_trace_headers_while_a_trace_is_active()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var url = receiver.UrlFor(204, Guid.NewGuid().ToString("N"));
        var id = await CreateDestination(url);

        await Test(id);
        var headers = receiver.RequestsTo(url).Single().Headers;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(headers.ContainsKey("traceparent"), Is.False);
            Assert.That(headers.ContainsKey("tracestate"), Is.False);
        }
    }

    [TestCase(404, "Rejected", "ClientError")]
    [TestCase(503, "Failed", "ServerError")]
    public async Task Reports_what_the_destination_answered(int status, string outcome, string category)
    {
        var url = receiver.UrlFor(status, Guid.NewGuid().ToString("N"));
        var id = await CreateDestination(url);

        var result = await Test(id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("outcome").GetString(), Is.EqualTo(outcome));
            Assert.That(result.GetProperty("httpStatus").GetInt32(), Is.EqualTo(status));
            Assert.That(result.GetProperty("errorCategory").GetString(), Is.EqualTo(category));
            Assert.That(receiver.RequestsTo(url), Has.Count.EqualTo(1), "a test isn't retried");
        }
    }

    [Test]
    public async Task Goes_through_the_SSRF_guard()
    {
        var id = await CreateDestination(new Uri("http://10.255.255.1/hook"));

        var result = await Test(id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("outcome").GetString(), Is.EqualTo("Blocked"));
            Assert.That(result.GetProperty("errorCategory").GetString(), Is.EqualTo("SsrfGuard"));
        }
    }

    [Test]
    public async Task Answers_404_for_an_unknown_destination()
    {
        using var response = await host.Client.PostAsync(new Uri($"/api/destinations/{Guid.NewGuid()}/test", UriKind.Relative), null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    async Task<JsonElement> Test(Guid id)
    {
        using var response = await host.Client.PostAsync(new Uri($"/api/destinations/{id}/test", UriKind.Relative), null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    async Task<Guid> CreateDestination(Uri url, string? signingSecret = null, bool enabled = true)
    {
        using var response = await host.Client.PostAsJsonAsync(new Uri("/api/destinations", UriKind.Relative), new { name = $"destination-{Guid.NewGuid():N}", type = "Webhook", url = url.AbsoluteUri, signingSecret, enabled });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
