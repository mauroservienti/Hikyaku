using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary>Roles read from real tokens, see docs/design.md section 5.3.</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class AuthorizationTests(DatabaseEngine engine)
{
    static readonly Uri Destinations = new("/api/destinations", UriKind.Relative);
    static readonly Uri AuditLog = new("/api/audit-log", UriKind.Relative);

    StubIdentityProvider identityProvider = null!;
    ApiHost host = null!;
    Uri destination = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        identityProvider = await StubIdentityProvider.Start();
        host = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings(new()
        {
            ["Hikyaku:Authentication:RoleBasedAuthorizationEnabled"] = "true",
        }));

        using var response = await Send(HttpMethod.Post, Destinations, Token("admin"), NewDestination());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        destination = new Uri($"/api/destinations/{id}", UriKind.Relative);
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        await host.DisposeAsync();
        await identityProvider.DisposeAsync();
    }

    [TestCase("reader", HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [TestCase("writer", HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [TestCase("admin", HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.OK)]
    [TestCase("Writer", HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [TestCase("operator", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    public async Task Allows_what_the_role_permits(string role, HttpStatusCode read, HttpStatusCode edit, HttpStatusCode create, HttpStatusCode audit)
    {
        var token = Token(role);

        using var readResponse = await Send(HttpMethod.Get, Destinations, token);
        using var editResponse = await Send(HttpMethod.Put, destination, token, new { name = Guid.NewGuid().ToString("N"), type = "Zapier" });
        using var createResponse = await Send(HttpMethod.Post, Destinations, token, NewDestination());
        using var auditResponse = await Send(HttpMethod.Get, AuditLog, token);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(readResponse.StatusCode, Is.EqualTo(read), "read destinations");
            Assert.That(editResponse.StatusCode, Is.EqualTo(edit), "edit a destination");
            Assert.That(createResponse.StatusCode, Is.EqualTo(create), "create a destination");
            Assert.That(auditResponse.StatusCode, Is.EqualTo(audit), "read the audit log");
        }
    }

    [TestCase("/api/deliveries")]
    [TestCase("/api/error-queue")]
    [TestCase("/api/health-report")]
    public async Task Lets_readers_read(string path)
    {
        var uri = new Uri(path, UriKind.Relative);

        using var reader = await Send(HttpMethod.Get, uri, Token("reader"));
        using var other = await Send(HttpMethod.Get, uri, Token("operator"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reader.StatusCode, Is.EqualTo(HttpStatusCode.OK), "reader");
            Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "unknown role");
        }
    }

    [TestCase("reader", HttpStatusCode.Forbidden)]
    [TestCase("writer", HttpStatusCode.NotFound)]
    public async Task Lets_writers_acknowledge_error_queue_entries(string role, HttpStatusCode expected)
    {
        using var response = await Send(HttpMethod.Post, new Uri($"/api/error-queue/{long.MaxValue}/acknowledge", UriKind.Relative), Token(role));

        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    [TestCase("reader", new[] { "reader" })]
    [TestCase("Writer", new[] { "writer" })]
    [TestCase("operator", new string[0])]
    public async Task Tells_the_user_their_roles(string role, string[] expected)
    {
        using var response = await Send(HttpMethod.Get, new Uri("/api/me", UriKind.Relative), Token(role));
        var me = await response.Content.ReadFromJsonAsync<JsonElement>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "even without a role");
            Assert.That(me.GetProperty("subjectId").GetString(), Is.EqualTo("user-1"));
            Assert.That(me.GetProperty("name").GetString(), Is.EqualTo("ada"));
            Assert.That(me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()), Is.EqualTo(expected));
        }
    }

    [Test]
    public async Task Refuses_a_token_without_roles()
    {
        using var response = await Send(HttpMethod.Get, Destinations, identityProvider.Token());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Reads_roles_from_a_nested_claim()
    {
        await using var keycloak = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings(new()
        {
            ["Hikyaku:Authentication:RoleBasedAuthorizationEnabled"] = "true",
            ["Hikyaku:Authentication:RolesClaim"] = "realm_access.roles",
        }));
        var token = identityProvider.Token(new Dictionary<string, object?> { ["realm_access"] = new Dictionary<string, object> { ["roles"] = new[] { "offline_access", "admin" } } });

        using var response = await keycloak.Client.SendAsync(Request(HttpMethod.Get, AuditLog, token));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Makes_every_user_an_admin_while_role_based_authorization_is_off()
    {
        await using var open = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings());

        using var response = await open.Client.SendAsync(Request(HttpMethod.Get, AuditLog, Token("reader")));
        using var me = await open.Client.SendAsync(Request(HttpMethod.Get, new Uri("/api/me", UriKind.Relative), Token("reader")));
        var roles = (await me.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("roles").EnumerateArray().Select(r => r.GetString());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(roles, Is.EqualTo(new[] { "admin" }));
        }
    }

    string Token(string role) => identityProvider.Token(new Dictionary<string, object?> { ["roles"] = new[] { role } });

    static object NewDestination() => new { name = Guid.NewGuid().ToString("N"), type = "Zapier", url = "https://hooks.zapier.com/hooks/catch/1/abc/" };

    Task<HttpResponseMessage> Send(HttpMethod method, Uri uri, string token, object? body = null) =>
        host.Client.SendAsync(Request(method, uri, token, body));

    static HttpRequestMessage Request(HttpMethod method, Uri uri, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, uri) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}
