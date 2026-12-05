using System.Net;
using System.Net.Sockets;
using System.Text;
using Hikyaku.Delivery.Outbound;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests.Outbound;

public class OutboundHttpTests
{
    [TestCase("https://hooks.zapier.com/hooks/catch/1/abc/", true, null)]
    [TestCase("https://example.com/hook", false, null)]
    [TestCase("http://example.com/hook", false, "HTTPS")]
    [TestCase("https://user:pass@example.com/hook", false, "credentials")]
    [TestCase("https://hooks.zapier.com.evil.example/hook", true, "hooks.zapier.com")]
    [TestCase("https://example.com/hook", true, "hooks.zapier.com")]
    public void Validates_destination_urls(string url, bool zapier, string? error)
    {
        var result = OutboundHttp.Validate(new Uri(url), zapier, new OutboundOptions());

        Assert.That(result, error is null ? Is.Null : Does.Contain(error));
    }

    [Test]
    public void Allows_plain_http_only_when_configured() =>
        Assert.That(OutboundHttp.Validate(new Uri("http://example.com/hook"), zapier: false, new OutboundOptions { AllowHttp = true }), Is.Null);

    [Test]
    public async Task Refuses_to_connect_to_loopback()
    {
        using var server = new StubServer("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");
        using var client = new HttpClient(OutboundHttp.CreateHandler(new OutboundOptions { AllowHttp = true }));

        var exception = await Assert.CatchAsync<HttpRequestException>(() => client.GetAsync(server.Url));

        Assert.That(exception?.InnerException, Is.TypeOf<OutboundRequestBlockedException>());
    }

    [Test]
    public async Task Connects_to_an_allowed_network()
    {
        using var server = new StubServer("HTTP/1.1 204 No Content\r\n\r\n");
        using var client = new HttpClient(OutboundHttp.CreateHandler(new OutboundOptions { AllowHttp = true, AllowedNetworks = [IPNetwork.Parse("127.0.0.0/8")] }));

        using var response = await client.GetAsync(server.Url);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }

    [Test]
    public async Task Does_not_follow_redirects()
    {
        using var server = new StubServer("HTTP/1.1 302 Found\r\nLocation: http://169.254.169.254/latest/meta-data/\r\nContent-Length: 0\r\n\r\n");
        using var client = new HttpClient(OutboundHttp.CreateHandler(new OutboundOptions { AllowHttp = true, AllowedNetworks = [IPNetwork.Parse("127.0.0.0/8")] }));

        using var response = await client.GetAsync(server.Url);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Found));
    }

    /// <summary>Answers every connection on 127.0.0.1 with a fixed response.</summary>
    sealed class StubServer : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();

        public StubServer(string response)
        {
            listener.Start();
            _ = Serve(Encoding.ASCII.GetBytes(response));
        }

        public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/hook");

        async Task Serve(byte[] response)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    _ = await stream.ReadAsync(buffer, stop.Token);
                    await stream.WriteAsync(response, stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }
    }
}
