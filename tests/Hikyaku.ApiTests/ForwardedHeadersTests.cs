using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary>
/// A reverse proxy's X-Forwarded-* headers, trusted as ServiceControl trusts them, see docs/design.md section 5.8.
/// HSTS shows whether Hikyaku saw the original HTTPS request.
/// </summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class ForwardedHeadersTests(DatabaseEngine engine)
{
    [Test]
    public async Task Trusts_any_proxy_by_default_as_ServiceControl_does()
    {
        await using var host = await Start(new());

        Assert.That(await SeesHttps(host), Is.True);
    }

    [Test]
    public async Task Ignores_the_headers_when_disabled()
    {
        await using var host = await Start(new() { ["Hikyaku:ForwardedHeaders:Enabled"] = "false" });

        Assert.That(await SeesHttps(host), Is.False);
    }

    [TestCase("Hikyaku:ForwardedHeaders:KnownProxies", "10.0.0.5, proxy.example.com", "proxy.example.com")]
    [TestCase("Hikyaku:ForwardedHeaders:KnownNetworks", "10.0.0.0", "10.0.0.0")]
    public async Task Refuses_invalid_proxies(string setting, string value, string invalid)
    {
        var exception = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(async () => await Start(new() { [setting] = value }));

        Assert.That(exception!.Message, Does.Contain(invalid));
    }

    Task<ApiHost> Start(Dictionary<string, string?> settings)
    {
        // HSTS is only sent outside Development
        settings["environment"] = "Production";
        return ApiHost.Start(engine, settings: settings);
    }

    static async Task<bool> SeesHttps(ApiHost host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/health", UriKind.Relative));
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "hikyaku.example.com");
        request.Headers.Add("X-Forwarded-For", "203.0.113.50");

        using var response = await host.Client.SendAsync(request);
        return response.Headers.Contains("Strict-Transport-Security");
    }
}
