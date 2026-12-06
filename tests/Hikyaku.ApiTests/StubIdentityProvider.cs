using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Hikyaku.ApiTests;

/// <summary>
/// An OIDC issuer on the loopback interface: it publishes its metadata and signing key, and issues access tokens
/// directly, without a sign-in.
/// </summary>
sealed class StubIdentityProvider : IAsyncDisposable
{
    public const string Audience = "api://hikyaku-tests";

    readonly WebApplication app;
    readonly RsaSecurityKey signingKey = NewKey();

    StubIdentityProvider(WebApplication app) => this.app = app;

    /// <summary>The issuer URL, without a trailing slash, as tokens carry it.</summary>
    public string Authority { get; private set; } = "";

    public static async Task<StubIdentityProvider> Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var provider = new StubIdentityProvider(builder.Build());
        provider.app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
        {
            issuer = provider.Authority,
            jwks_uri = $"{provider.Authority}/keys",
            id_token_signing_alg_values_supported = new[] { SecurityAlgorithms.RsaSha256 },
        }));
        provider.app.MapGet("/keys", provider.Keys);
        await provider.app.StartAsync();
        provider.Authority = provider.app.Urls.Single().TrimEnd('/');

        return provider;
    }

    /// <summary>
    /// A token for <see cref="Audience"/> with the claims Hikyaku needs by default, <c>sub</c> and
    /// <c>preferred_username</c>, plus <paramref name="claims"/>. A null value leaves that claim out.
    /// </summary>
    public string Token(IDictionary<string, object?>? claims = null, string audience = Audience, string? issuer = null, DateTime? expires = null, SecurityKey? key = null)
    {
        var all = new Dictionary<string, object?> { ["sub"] = "user-1", ["preferred_username"] = "ada" };
        foreach (var (name, value) in claims ?? new Dictionary<string, object?>())
        {
            all[name] = value;
        }

        var expiry = expires ?? DateTime.UtcNow.AddMinutes(5);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Authority,
            Audience = audience,
            IssuedAt = expiry.AddMinutes(-10),
            NotBefore = expiry.AddMinutes(-10),
            Expires = expiry,
            Claims = all.Where(claim => claim.Value is not null).ToDictionary(claim => claim.Key, claim => claim.Value!),
            SigningCredentials = new SigningCredentials(key ?? signingKey, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>Hikyaku settings that trust this provider, plus <paramref name="settings"/>.</summary>
    public Dictionary<string, string?> Settings(Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>
        {
            ["Hikyaku:Authentication:Source"] = "Explicit",
            ["Hikyaku:Authentication:Authority"] = Authority,
            ["Hikyaku:Authentication:Audience"] = Audience,
            ["Hikyaku:Authentication:RequireHttpsMetadata"] = "false",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        return all;
    }

    /// <summary>A key the provider doesn't publish, to sign tokens Hikyaku must refuse.</summary>
    public static SecurityKey OtherKey() => NewKey();

    IResult Keys()
    {
        var parameters = signingKey.Rsa.ExportParameters(includePrivateParameters: false);
        return Results.Json(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    use = "sig",
                    alg = SecurityAlgorithms.RsaSha256,
                    kid = signingKey.KeyId,
                    n = Base64UrlEncoder.Encode(parameters.Modulus),
                    e = Base64UrlEncoder.Encode(parameters.Exponent),
                },
            },
        });
    }

    static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
