using System.Security.Claims;
using System.Text.Json;

namespace Hikyaku.Api;

/// <summary>
/// Reads Hikyaku's roles from an access token, as ServiceControl does (docs/design.md section 5.3). The roles claim is
/// a claim name such as <c>roles</c> or <c>cognito:groups</c>, or a dotted path into a JSON object claim such as
/// <c>realm_access.roles</c>. Its value can be a string or an array. Role names match case-insensitively, and names
/// other than ServiceControl's three are ignored.
/// </summary>
static class TokenRoles
{
    static readonly string[] Known = [ApiRoles.Reader, ApiRoles.Writer, ApiRoles.Admin];

    public static IReadOnlyList<string> Read(ClaimsPrincipal principal, string rolesClaim)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrEmpty(rolesClaim);

        return [.. Values(principal, rolesClaim)
            .Select(value => Known.FirstOrDefault(role => string.Equals(role, value.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OfType<string>()
            .Distinct()];
    }

    static IEnumerable<string> Values(ClaimsPrincipal principal, string rolesClaim)
    {
        // A claim with the whole name wins, so namespaced names with dots such as https://example.com/roles work
        var direct = principal.FindAll(rolesClaim).ToList();
        if (direct.Count > 0)
        {
            return direct.SelectMany(claim => Strings(claim.Value));
        }

        var dot = rolesClaim.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return [];
        }

        var path = rolesClaim[(dot + 1)..].Split('.');
        return principal.FindAll(rolesClaim[..dot]).SelectMany(claim => Navigate(claim.Value, path));
    }

    static List<string> Navigate(string json, string[] path)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return [];
        }

        using (document)
        {
            var element = document.RootElement;
            foreach (var segment in path)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(segment, out element))
                {
                    return [];
                }
            }

            return Strings(element);
        }
    }

    /// <summary>A claim value is a role, or a JSON array of roles when the claim held one.</summary>
    static List<string> Strings(string value)
    {
        if (!value.StartsWith('['))
        {
            return [value];
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            return Strings(document.RootElement);
        }
        catch (JsonException)
        {
            return [value];
        }
    }

    static List<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => [.. element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        _ => [],
    };
}
