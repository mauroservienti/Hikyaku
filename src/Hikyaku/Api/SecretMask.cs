using Hikyaku.Delivery.Outbound;

namespace Hikyaku.Api;

/// <summary>
/// The forms the API shows instead of secrets, see docs/design.md section 5.4. A masked URL keeps the scheme, host
/// and port, so people can tell destinations apart, and hides the path and query, which carry the secret.
/// </summary>
static class SecretMask
{
    public const string Mask = "****";

    // Every Zapier catch hook starts with these segments, so they reveal nothing
    static readonly string[] ZapierPrefix = ["hooks", "catch"];

    public static string Url(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        var zapier = string.Equals(url.IdnHost, OutboundHttp.ZapierHost, StringComparison.OrdinalIgnoreCase);
        var segments = url.AbsolutePath.Split('/');
        for (var i = 0; i < segments.Length; i++)
        {
            var keep = segments[i].Length == 0 || (zapier && i >= 1 && i <= ZapierPrefix.Length && segments[i] == ZapierPrefix[i - 1]);
            if (!keep)
            {
                segments[i] = Mask;
            }
        }

        var masked = url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + string.Join('/', segments);
        return url.Query.Length > 0 ? masked + "?" + Mask : masked;
    }
}
