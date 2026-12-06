using System.Net;
using System.Net.Sockets;

namespace Hikyaku.Delivery.Outbound;

/// <summary>
/// Builds the one HTTP handler every delivery goes through, see docs/design.md section 5.5.
/// </summary>
public static class OutboundHttp
{
    public const string ZapierHost = "hooks.zapier.com";

    /// <summary>The name of the <c>HttpClient</c> deliveries use.</summary>
    public const string ClientName = "Hikyaku.Delivery";

    /// <summary>
    /// Addresses are checked when connecting, not when the URL is validated, so a DNS answer that changes between the
    /// two (DNS rebinding) can't reach a refused address. Redirects aren't followed and no proxy is used.
    /// Requests aren't traced: .NET's HTTP spans record the URL path, which can be a secret (section 5.4), and the
    /// <c>traceparent</c> header would hand Hikyaku's trace IDs to third parties.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(OutboundOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var policy = new AddressPolicy(options.AllowedNetworks);

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = options.Timeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (context, cancellationToken) => Connect(policy, context.DnsEndPoint, cancellationToken),
            // Without a propagator the handler neither starts an activity nor adds trace headers
            ActivityHeadersPropagator = null,
        };
    }

    /// <summary>
    /// Returns why <paramref name="url"/> can't be a destination URL, or null when it can.
    /// </summary>
    public static string? Validate(Uri url, bool zapier, OutboundOptions options)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);

        if (!url.IsAbsoluteUri)
        {
            return "The URL must be absolute.";
        }

        if (url.Scheme != Uri.UriSchemeHttps && !(options.AllowHttp && url.Scheme == Uri.UriSchemeHttp))
        {
            return options.AllowHttp ? "The URL must use HTTPS or HTTP." : "The URL must use HTTPS.";
        }

        if (!string.IsNullOrEmpty(url.UserInfo))
        {
            return "The URL must not contain credentials.";
        }

        if (zapier && !string.Equals(url.IdnHost, ZapierHost, StringComparison.OrdinalIgnoreCase))
        {
            return $"Zapier destinations must use {ZapierHost}.";
        }

        return null;
    }

    static async ValueTask<Stream> Connect(AddressPolicy policy, DnsEndPoint endPoint, CancellationToken cancellationToken)
    {
        var addresses = IPAddress.TryParse(endPoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);

        var allowed = addresses.Where(policy.IsAllowed).ToArray();
        if (allowed.Length == 0)
        {
            // The host isn't named: destination URLs are secrets (section 5.4)
            throw new OutboundRequestBlockedException("The destination resolves only to addresses deliveries may not reach. Add the network to Outbound:AllowedNetworks to allow it.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, endPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
