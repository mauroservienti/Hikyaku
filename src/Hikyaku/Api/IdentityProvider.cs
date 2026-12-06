using System.Text.Json;
using System.Text.Json.Serialization;
using Hikyaku.Configuration;

namespace Hikyaku.Api;

/// <summary>The identity provider whose access tokens the API accepts, resolved once at startup.</summary>
/// <param name="ServiceControlUrl">Where the settings were read from, or null when they're Hikyaku's own.</param>
/// <param name="AuthorityPinned">True when the authority comes from Hikyaku's settings rather than ServiceControl.</param>
/// <param name="SignIn">How the UI signs users in.</param>
sealed record IdentityProvider(Uri Authority, string Audience, Uri? ServiceControlUrl, bool AuthorityPinned, SignIn SignIn)
{
    /// <summary>ServiceControl's anonymous endpoint that tells ServicePulse how to sign in.</summary>
    public const string ServiceControlPath = "api/authentication/configuration";

    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Returns null when authentication is disabled. With ServiceControl as the source, reads its settings once, see
    /// docs/design.md section 5.2: if that fails, or ServiceControl has authentication disabled, startup fails, so
    /// Hikyaku never runs without authentication by accident. Hikyaku's own Authority and Audience settings win over
    /// the values read.
    /// </summary>
    /// <remarks>
    /// Synchronous on purpose: it runs before the host is built, and an await there would let the host be built on
    /// another thread, which hosting tools such as <c>WebApplicationFactory</c> don't expect.
    /// </remarks>
    public static IdentityProvider? Resolve(HikyakuSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var authentication = settings.Authentication;
        if (!authentication.Enabled)
        {
            return null;
        }

        var spa = authentication.Spa;
        if (authentication.Source == AuthenticationSource.Explicit)
        {
            var explicitSignIn = new SignIn(
                spa.ClientId,
                spa.Authority?.AbsoluteUri ?? authentication.Authority!.OriginalString,
                spa.ApiScopes,
                SignInScopes.Compose(spa.ApiScopes, spa.OfflineAccessScopeEnabled ?? true));
            return new IdentityProvider(authentication.Authority!, authentication.Audience!, ServiceControlUrl: null, AuthorityPinned: true, explicitSignIn);
        }

        var url = new Uri(WithTrailingSlash(settings.ServiceControl.Url!), ServiceControlPath);
        var published = Read(url);

        if (!published.Enabled)
        {
            throw new InvalidOperationException($"ServiceControl at {url} has authentication disabled, and Hikyaku doesn't run without it. Enable authentication in ServiceControl, set Authentication:Source to Explicit to configure the identity provider in Hikyaku, or set Authentication:Enabled to false for development.");
        }

        var authority = authentication.Authority ?? AbsoluteUrl(published.Authority)
            ?? throw new InvalidOperationException($"ServiceControl at {url} didn't return an absolute authority URL. Set Authentication:Authority in Hikyaku.");
        var audience = authentication.Audience ?? (string.IsNullOrWhiteSpace(published.Audience) ? null : published.Audience)
            ?? throw new InvalidOperationException($"ServiceControl at {url} didn't return an audience. Set Authentication:Audience in Hikyaku.");

        if (authority.Scheme != Uri.UriSchemeHttps && authentication.RequireHttpsMetadata)
        {
            throw new InvalidOperationException($"ServiceControl at {url} returned an authority without HTTPS, {authority}. Set Authentication:RequireHttpsMetadata to false for development.");
        }

        // ServicePulse's sign-in settings, unless Hikyaku sets its own. ServiceControl before 6.18.3 returns no scopes.
        var apiScopes = spa.ApiScopes ?? published.ApiScopes;
        var scopes = spa.ApiScopes is null && spa.OfflineAccessScopeEnabled is null && published.Scopes is not null
            ? published.Scopes
            : SignInScopes.Compose(apiScopes, spa.OfflineAccessScopeEnabled ?? true);
        var signIn = new SignIn(spa.ClientId ?? published.ClientId, spa.Authority?.AbsoluteUri ?? published.Authority, apiScopes, scopes);

        return new IdentityProvider(authority, audience, settings.ServiceControl.Url, AuthorityPinned: authentication.Authority is not null, signIn);
    }

    static PublishedAuthentication Read(Uri url)
    {
        using var client = new HttpClient { Timeout = Timeout };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = client.Send(request);
            response.EnsureSuccessStatusCode();
            using var body = response.Content.ReadAsStream();
            return JsonSerializer.Deserialize<PublishedAuthentication>(body)
                ?? throw new JsonException("The response was empty.");
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            throw new InvalidOperationException($"Couldn't read the identity provider from ServiceControl at {url}: {exception.Message} Check ServiceControl:Url, or set Authentication:Source to Explicit to configure the identity provider in Hikyaku.", exception);
        }
    }

    static Uri WithTrailingSlash(Uri url) => url.AbsoluteUri.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");

    static Uri? AbsoluteUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var url) ? url : null;

    /// <summary>
    /// ServiceControl's response. <c>authority</c> is where ServicePulse signs in: ServiceControl's own authority
    /// unless <c>Authentication.ServicePulse.Authority</c> overrides it.
    /// </summary>
    sealed record PublishedAuthentication(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("authority")] string? Authority,
        [property: JsonPropertyName("audience")] string? Audience,
        [property: JsonPropertyName("client_id")] string? ClientId,
        [property: JsonPropertyName("api_scopes")] string? ApiScopes,
        [property: JsonPropertyName("scopes")] string? Scopes);
}

/// <summary>How the UI signs users in, as ServicePulse does.</summary>
/// <param name="ApiScopes">As configured: a JSON array or a space-separated list.</param>
/// <param name="Scopes">Everything the UI requests, see <see cref="SignInScopes.Compose"/>.</param>
sealed record SignIn(string? ClientId, string? Authority, string? ApiScopes, string Scopes);
