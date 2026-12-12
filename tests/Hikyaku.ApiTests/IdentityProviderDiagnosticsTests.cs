using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Hikyaku.Storage;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary>What an operator reads in the log when the identity provider's settings are wrong (issue #122).</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class IdentityProviderDiagnosticsTests(DatabaseEngine engine)
{
    const string diagnosticsCategory = "Hikyaku.Api.IdentityProviderDiagnostics";

    StubIdentityProvider identityProvider = null!;

    [OneTimeSetUp]
    public async Task StartIdentityProvider() => identityProvider = await StubIdentityProvider.Start();

    [OneTimeTearDown]
    public async Task StopIdentityProvider() => await identityProvider.DisposeAsync();

    [Test]
    public async Task Logs_the_issuer_it_accepts_at_startup()
    {
        await using var host = await Start(identityProvider.Authority);

        var entry = await host.Logs.WaitFor(e => e.Category == diagnosticsCategory);

        Assert.That(entry, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry!.Level, Is.EqualTo(LogLevel.Information));
            Assert.That(entry.Message, Does.Contain($"access tokens must be issued by {identityProvider.Authority}"));
        }
    }

    [Test]
    public async Task Explains_that_the_metadata_cant_be_reached()
    {
        var authority = $"http://127.0.0.1:{ClosedPort()}/realms/hikyaku";
        await using var host = await Start(authority);

        using var first = await Get(host, identityProvider.Token());
        using var second = await Get(host, identityProvider.Token());
        var entry = await host.Logs.WaitFor(e => e.Category == diagnosticsCategory && e.Level == LogLevel.Warning);

        Assert.That(entry, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(entry!.Message, Does.Contain($"metadata at {authority}/.well-known/openid-configuration can't be read, because Connection refused"));
            Assert.That(entry.Message, Does.Contain("HIKYAKU_AUTHENTICATION_AUTHORITY"));
            // At startup or for the first call, not for every call
            Assert.That(host.Logs.Entries.Count(e => e.Category == diagnosticsCategory), Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Explains_that_the_authority_has_no_metadata()
    {
        await using var host = await Start(identityProvider.Authority + "/no-such-realm");

        var entry = await host.Logs.WaitFor(e => e.Category == diagnosticsCategory && e.Level == LogLevel.Warning);

        Assert.That(entry?.Message, Does.Contain("because it returned HTTP 404 Not Found"));
    }

    [Test]
    public async Task Names_the_issuer_of_a_refused_token()
    {
        await using var host = await Start(identityProvider.Authority);
        await host.Logs.WaitFor(e => e.Category == diagnosticsCategory);

        using var response = await Get(host, identityProvider.Token(issuer: "https://issuer.example.com"));
        var entry = await host.Logs.WaitFor(e => e.Category == diagnosticsCategory && e.Level == LogLevel.Warning);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(entry?.Message, Does.Contain($"An access token issued by https://issuer.example.com was refused: Hikyaku accepts tokens issued by {identityProvider.Authority}"));
    }

    [Test]
    public async Task Leaves_other_refusals_to_the_default_log()
    {
        await using var host = await Start(identityProvider.Authority);
        await host.Logs.WaitFor(e => e.Category == diagnosticsCategory);

        using var response = await Get(host, identityProvider.Token(expires: DateTime.UtcNow.AddMinutes(-10)));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(host.Logs.Entries.Where(e => e.Category == diagnosticsCategory && e.Level == LogLevel.Warning), Is.Empty);
    }

    Task<ApiHost> Start(string authority) =>
        ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings(new() { ["Hikyaku:Authentication:Authority"] = authority }));

    static async Task<HttpResponseMessage> Get(ApiHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/destinations", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await host.Client.SendAsync(request);
    }

    /// <summary>A loopback port nothing listens on.</summary>
    static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
