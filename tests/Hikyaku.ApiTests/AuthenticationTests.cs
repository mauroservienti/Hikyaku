using System.Net;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
public class AuthenticationTests(DatabaseEngine engine)
{
    [Test]
    public async Task Refuses_every_API_request_while_authentication_is_enabled()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true);

        using var response = await host.Client.GetAsync(new Uri("/api/destinations", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Keeps_the_health_endpoint_anonymous()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true);

        using var response = await host.Client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
