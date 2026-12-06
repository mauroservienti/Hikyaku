using System.Text.Json.Serialization;
using Hikyaku.Configuration;

namespace Hikyaku.Api;

/// <summary>
/// <c>GET /api/auth/configuration</c>: how the UI signs in, in the shape ServiceControl's
/// <c>/api/authentication/configuration</c> gives ServicePulse. Anonymous, since the UI calls it before signing in.
/// See docs/design.md sections 5.2 and 7.
/// </summary>
static class AuthConfigurationEndpoint
{
    public static void MapAuthConfiguration(this RouteGroupBuilder api) =>
        api.MapGet("/auth/configuration", Get).AllowAnonymous();

    // The identity provider isn't registered when authentication is disabled
    static AuthConfiguration Get(HikyakuSettings settings, IServiceProvider services)
    {
        var identityProvider = services.GetService<IdentityProvider>();
        var authentication = settings.Authentication;
        if (!authentication.Enabled || identityProvider is null)
        {
            return new AuthConfiguration(Enabled: authentication.Enabled, RoleBasedAuthorizationEnabled: false, null, null, null, null, null);
        }

        var signIn = identityProvider.SignIn;
        return new AuthConfiguration(
            Enabled: true,
            RoleBasedAuthorizationEnabled: authentication.RoleBasedAuthorizationEnabled,
            ClientId: signIn.ClientId,
            Authority: signIn.Authority,
            Audience: identityProvider.Audience,
            ApiScopes: signIn.ApiScopes,
            Scopes: signIn.Scopes);
    }
}

sealed record AuthConfiguration(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("role_based_authorization_enabled")] bool RoleBasedAuthorizationEnabled,
    [property: JsonPropertyName("client_id")] string? ClientId,
    [property: JsonPropertyName("authority")] string? Authority,
    [property: JsonPropertyName("audience")] string? Audience,
    [property: JsonPropertyName("api_scopes")] string? ApiScopes,
    [property: JsonPropertyName("scopes")] string? Scopes);
