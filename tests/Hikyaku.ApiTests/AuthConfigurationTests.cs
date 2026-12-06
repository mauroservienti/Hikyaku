using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary><c>GET /api/auth/configuration</c>, in the shape ServiceControl gives ServicePulse.</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class AuthConfigurationTests(DatabaseEngine engine)
{
    static readonly Uri Configuration = new("/api/auth/configuration", UriKind.Relative);
    const string ApiScopes = """["api://hikyaku/api.access"]""";

    StubIdentityProvider identityProvider = null!;

    [OneTimeSetUp]
    public async Task StartIdentityProvider() => identityProvider = await StubIdentityProvider.Start();

    [OneTimeTearDown]
    public async Task StopIdentityProvider() => await identityProvider.DisposeAsync();

    [Test]
    public async Task Says_authentication_is_off_when_it_is_disabled()
    {
        await using var host = await ApiHost.Start(engine);

        var configuration = await Get(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(configuration.GetProperty("role_based_authorization_enabled").GetBoolean(), Is.False);
        }
    }

    [Test]
    public async Task Publishes_Hikyaku_own_sign_in_settings_without_a_token()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings(new()
        {
            ["Hikyaku:Authentication:RoleBasedAuthorizationEnabled"] = "true",
            ["Hikyaku:Authentication:Spa:ClientId"] = "hikyaku-ui",
            ["Hikyaku:Authentication:Spa:ApiScopes"] = ApiScopes,
        }));

        var configuration = await Get(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(configuration.GetProperty("role_based_authorization_enabled").GetBoolean(), Is.True);
            Assert.That(configuration.GetProperty("client_id").GetString(), Is.EqualTo("hikyaku-ui"));
            Assert.That(configuration.GetProperty("authority").GetString(), Is.EqualTo(identityProvider.Authority));
            Assert.That(configuration.GetProperty("audience").GetString(), Is.EqualTo(StubIdentityProvider.Audience));
            Assert.That(configuration.GetProperty("api_scopes").GetString(), Is.EqualTo(ApiScopes));
            Assert.That(configuration.GetProperty("scopes").GetString(), Is.EqualTo("api://hikyaku/api.access openid profile email offline_access"));
        }
    }

    [Test]
    public async Task Leaves_out_offline_access_and_signs_in_elsewhere_when_configured()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true, settings: identityProvider.Settings(new()
        {
            ["Hikyaku:Authentication:Spa:Authority"] = "https://sign-in.example.com/tenant/v2.0",
            ["Hikyaku:Authentication:Spa:ApiScopes"] = ApiScopes,
            ["Hikyaku:Authentication:Spa:OfflineAccessScopeEnabled"] = "false",
        }));

        var configuration = await Get(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration.GetProperty("authority").GetString(), Is.EqualTo("https://sign-in.example.com/tenant/v2.0"));
            Assert.That(configuration.GetProperty("scopes").GetString(), Is.EqualTo("api://hikyaku/api.access openid profile email"));
        }
    }

    [Test]
    public async Task Passes_on_ServicePulse_sign_in_settings()
    {
        await using var serviceControl = await StubServiceControl.Start(new
        {
            enabled = true,
            authority = identityProvider.Authority,
            audience = StubIdentityProvider.Audience,
            client_id = "servicepulse",
            api_scopes = ApiScopes,
            scopes = "api://hikyaku/api.access openid profile email",
        });
        await using var host = await StartWithServiceControl(serviceControl);

        var configuration = await Get(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration.GetProperty("client_id").GetString(), Is.EqualTo("servicepulse"));
            Assert.That(configuration.GetProperty("authority").GetString(), Is.EqualTo(identityProvider.Authority));
            Assert.That(configuration.GetProperty("audience").GetString(), Is.EqualTo(StubIdentityProvider.Audience));
            Assert.That(configuration.GetProperty("api_scopes").GetString(), Is.EqualTo(ApiScopes));
            Assert.That(configuration.GetProperty("scopes").GetString(), Is.EqualTo("api://hikyaku/api.access openid profile email"), "ServiceControl's choice about offline_access is kept");
        }
    }

    [Test]
    public async Task Composes_scopes_for_a_ServiceControl_that_returns_none()
    {
        await using var serviceControl = await StubServiceControl.Start(new
        {
            enabled = true,
            authority = identityProvider.Authority,
            audience = StubIdentityProvider.Audience,
            client_id = "servicepulse",
            api_scopes = ApiScopes,
        });
        await using var host = await StartWithServiceControl(serviceControl);

        var configuration = await Get(host);

        Assert.That(configuration.GetProperty("scopes").GetString(), Is.EqualTo("api://hikyaku/api.access openid profile email offline_access"));
    }

    [Test]
    public async Task Prefers_the_sign_in_settings_set_in_Hikyaku()
    {
        await using var serviceControl = await StubServiceControl.Start(new
        {
            enabled = true,
            authority = identityProvider.Authority,
            audience = StubIdentityProvider.Audience,
            client_id = "servicepulse",
            api_scopes = """["api://servicecontrol/api.access"]""",
            scopes = "api://servicecontrol/api.access openid profile email offline_access",
        });
        await using var host = await StartWithServiceControl(serviceControl, new()
        {
            ["Hikyaku:Authentication:Spa:ClientId"] = "hikyaku-ui",
            ["Hikyaku:Authentication:Spa:ApiScopes"] = ApiScopes,
        });

        var configuration = await Get(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(configuration.GetProperty("client_id").GetString(), Is.EqualTo("hikyaku-ui"));
            Assert.That(configuration.GetProperty("api_scopes").GetString(), Is.EqualTo(ApiScopes));
            Assert.That(configuration.GetProperty("scopes").GetString(), Is.EqualTo("api://hikyaku/api.access openid profile email offline_access"));
        }
    }

    Task<ApiHost> StartWithServiceControl(StubServiceControl serviceControl, Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>
        {
            ["Hikyaku:ServiceControl:Url"] = serviceControl.Url.ToString(),
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = "false",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return ApiHost.Start(engine, authenticationEnabled: true, settings: all);
    }

    static async Task<JsonElement> Get(ApiHost host)
    {
        using var response = await host.Client.GetAsync(Configuration);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
