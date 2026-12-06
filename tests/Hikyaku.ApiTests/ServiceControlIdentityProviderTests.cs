using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary>Mode A, the default: the identity provider is read from ServiceControl, see docs/design.md section 5.2.</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class ServiceControlIdentityProviderTests(DatabaseEngine engine)
{
    static readonly Uri Destinations = new("/api/destinations", UriKind.Relative);

    StubIdentityProvider identityProvider = null!;

    [OneTimeSetUp]
    public async Task StartIdentityProvider() => identityProvider = await StubIdentityProvider.Start();

    [OneTimeTearDown]
    public async Task StopIdentityProvider() => await identityProvider.DisposeAsync();

    [Test]
    public async Task Accepts_tokens_from_the_identity_provider_ServiceControl_uses()
    {
        await using var serviceControl = await StubServiceControl.Start(Published(identityProvider.Authority, StubIdentityProvider.Audience));
        await using var host = await Start(serviceControl.Url);

        using var accepted = await Get(host, identityProvider.Token());
        using var otherAudience = await Get(host, identityProvider.Token(audience: "api://other"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(otherAudience.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
    }

    [Test]
    public async Task Prefers_the_authority_and_audience_set_in_Hikyaku()
    {
        await using var serviceControl = await StubServiceControl.Start(Published("https://elsewhere.example.com", "api://servicecontrol"));
        await using var host = await Start(serviceControl.Url, new()
        {
            ["Hikyaku:Authentication:Authority"] = identityProvider.Authority,
            ["Hikyaku:Authentication:Audience"] = StubIdentityProvider.Audience,
        });

        using var response = await Get(host, identityProvider.Token());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Refuses_to_start_when_ServiceControl_has_authentication_disabled()
    {
        await using var serviceControl = await StubServiceControl.Start(new { enabled = false });

        var exception = await Assert.CatchAsync(() => Start(serviceControl.Url));

        Assert.That(Messages(exception), Does.Contain("has authentication disabled"));
    }

    [Test]
    public async Task Refuses_to_start_when_ServiceControl_does_not_say_which_audience()
    {
        await using var serviceControl = await StubServiceControl.Start(new { enabled = true, authority = identityProvider.Authority });

        var exception = await Assert.CatchAsync(() => Start(serviceControl.Url));

        Assert.That(Messages(exception), Does.Contain("didn't return an audience"));
    }

    [Test]
    public async Task Refuses_to_start_when_ServiceControl_cannot_be_reached()
    {
        var exception = await Assert.CatchAsync(() => Start(new Uri($"http://127.0.0.1:{UnusedPort()}")));

        Assert.That(Messages(exception), Does.Contain("Couldn't read the identity provider from ServiceControl"));
    }

    static object Published(string authority, string audience) => new
    {
        enabled = true,
        authority,
        audience,
        client_id = "servicepulse",
        api_scopes = """["api://servicecontrol/api.access"]""",
    };

    Task<ApiHost> Start(Uri serviceControlUrl, Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>
        {
            ["Hikyaku:ServiceControl:Url"] = serviceControlUrl.ToString(),
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = "false",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return ApiHost.Start(engine, authenticationEnabled: true, settings: all);
    }

    static async Task<HttpResponseMessage> Get(ApiHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Destinations);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request);
    }

    static string Messages(Exception? exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }

    static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
