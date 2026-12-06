using System.Text.Json;

namespace Hikyaku.Configuration;

/// <summary>The scopes the UI requests when signing in, composed as ServiceControl composes ServicePulse's.</summary>
static class SignInScopes
{
    /// <summary>
    /// Reads API scopes as ServicePulse does: a JSON array, or a space-separated list. Returns null when a value that
    /// looks like a JSON array isn't one.
    /// </summary>
    public static IReadOnlyList<string>? ParseApiScopes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        if (!value.TrimStart().StartsWith('['))
        {
            return value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        try
        {
            var scopes = JsonSerializer.Deserialize<string?[]>(value);
            return scopes is null || scopes.Any(string.IsNullOrWhiteSpace) ? null : [.. scopes.OfType<string>()];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The API scopes, then <c>openid profile email</c>, then <c>offline_access</c> when enabled.</summary>
    public static string Compose(string? apiScopes, bool offlineAccess) =>
        string.Join(' ', [.. ParseApiScopes(apiScopes) ?? [], "openid", "profile", "email", .. offlineAccess ? new[] { "offline_access" } : []]);
}
