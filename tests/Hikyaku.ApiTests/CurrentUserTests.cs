using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary><c>/api/me</c>; the roles read from tokens are covered in <see cref="AuthorizationTests"/>.</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class CurrentUserTests(DatabaseEngine engine)
{
    static readonly Uri Me = new("/api/me", UriKind.Relative);

    [Test]
    public async Task Is_an_anonymous_admin_while_authentication_is_disabled()
    {
        await using var host = await ApiHost.Start(engine);

        var me = await host.Client.GetFromJsonAsync<JsonElement>(Me);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(me.GetProperty("subjectId").GetString(), Is.EqualTo("anonymous"));
            Assert.That(me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()), Is.EqualTo(new[] { "admin" }));
        }
    }

    [Test]
    public async Task Requires_a_token_while_authentication_is_enabled()
    {
        await using var identityProvider = await StubIdentityProvider.Start();
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings());

        using var response = await host.Client.GetAsync(Me);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }
}
