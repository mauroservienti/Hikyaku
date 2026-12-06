using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Hikyaku.Storage;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
public class AuthenticationTests(DatabaseEngine engine)
{
    static readonly Uri Destinations = new("/api/destinations", UriKind.Relative);

    StubIdentityProvider identityProvider = null!;

    [OneTimeSetUp]
    public async Task StartIdentityProvider() => identityProvider = await StubIdentityProvider.Start();

    [OneTimeTearDown]
    public async Task StopIdentityProvider() => await identityProvider.DisposeAsync();

    [Test]
    public async Task Refuses_every_API_request_while_the_identity_provider_comes_from_ServiceControl()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true);

        using var response = await Get(host, identityProvider.Token());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Keeps_the_health_endpoint_anonymous()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true);

        using var response = await host.Client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Accepts_a_token_from_the_identity_provider()
    {
        await using var host = await StartExplicit();

        using var response = await Get(host, identityProvider.Token());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [TestCase("none")]
    [TestCase("expired")]
    [TestCase("other audience")]
    [TestCase("other issuer")]
    [TestCase("other signing key")]
    [TestCase("no subject id")]
    [TestCase("no subject name")]
    public async Task Refuses_a_request_without_a_valid_token(string token)
    {
        await using var host = await StartExplicit();

        using var response = await Get(host, token switch
        {
            "none" => null,
            "expired" => identityProvider.Token(expires: DateTime.UtcNow.AddMinutes(-10)),
            "other audience" => identityProvider.Token(audience: "api://servicecontrol"),
            "other issuer" => identityProvider.Token(issuer: "https://issuer.example.com"),
            "other signing key" => identityProvider.Token(key: StubIdentityProvider.OtherKey()),
            "no subject id" => identityProvider.Token(new Dictionary<string, object?> { ["sub"] = null }),
            "no subject name" => identityProvider.Token(new Dictionary<string, object?> { ["preferred_username"] = null }),
            _ => throw new ArgumentOutOfRangeException(nameof(token)),
        });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Records_the_token_user_in_the_audit_log()
    {
        await using var host = await StartExplicit();

        await CreateDestination(host, identityProvider.Token());
        var entry = await host.Use(db => db.AuditLog.SingleAsync());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.SubjectId, Is.EqualTo("user-1"));
            Assert.That(entry.SubjectName, Is.EqualTo("ada"));
        }
    }

    [Test]
    public async Task Reads_the_user_from_the_configured_claims()
    {
        await using var host = await StartExplicit(new()
        {
            ["Hikyaku:Authentication:SubjectIdClaim"] = "oid",
            ["Hikyaku:Authentication:SubjectNameClaim"] = "name",
        });

        await CreateDestination(host, identityProvider.Token(new Dictionary<string, object?> { ["oid"] = "object-7", ["name"] = "Ada Lovelace" }));
        var entry = await host.Use(db => db.AuditLog.SingleAsync());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entry.SubjectId, Is.EqualTo("object-7"));
            Assert.That(entry.SubjectName, Is.EqualTo("Ada Lovelace"));
        }
    }

    Task<ApiHost> StartExplicit(Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>
        {
            ["Hikyaku:Authentication:Source"] = "Explicit",
            ["Hikyaku:Authentication:Authority"] = identityProvider.Authority,
            ["Hikyaku:Authentication:Audience"] = StubIdentityProvider.Audience,
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = "false",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return ApiHost.Start(engine, authenticationEnabled: true, settings: all);
    }

    static async Task<HttpResponseMessage> Get(ApiHost host, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Destinations);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await host.Client.SendAsync(request);
    }

    static async Task CreateDestination(ApiHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Destinations)
        {
            Content = JsonContent.Create(new { name = Guid.NewGuid().ToString("N"), type = "Zapier", url = "https://hooks.zapier.com/hooks/catch/1/abc/" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await host.Client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }
}
