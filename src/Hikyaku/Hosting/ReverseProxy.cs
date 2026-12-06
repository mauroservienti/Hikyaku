using Hikyaku.Configuration;
using Microsoft.AspNetCore.HttpOverrides;

namespace Hikyaku.Hosting;

/// <summary>
/// Applies a reverse proxy's <c>X-Forwarded-For</c>, <c>-Proto</c> and <c>-Host</c> headers, as ServiceControl does,
/// so HSTS and the logs see the original request. See docs/design.md section 5.8.
/// </summary>
static partial class ReverseProxy
{
    public static ForwardedHeadersOptions Options(ForwardedHeadersSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
        };

        // ASP.NET Core trusts loopback by default; the settings decide instead
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        if (settings.TrustsAllProxies)
        {
            // Every proxy in the chain, back to the original client
            options.ForwardLimit = null;
            return options;
        }

        foreach (var proxy in settings.Proxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in settings.Networks)
        {
            options.KnownIPNetworks.Add(network);
        }

        return options;
    }

    public static void UseReverseProxy(this WebApplication app, ForwardedHeadersSettings settings)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hikyaku.Hosting");
        if (!settings.Enabled)
        {
            return;
        }

        if (settings.TrustsAllProxies)
        {
            LogTrustingAllProxies(logger);
        }
        else if (settings.Proxies.Count == 0 && settings.Networks.Count == 0)
        {
            LogNoTrustedProxies(logger);
        }

        app.UseForwardedHeaders(Options(settings));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarded headers are trusted from any client, so a client can claim another address or scheme. Set ForwardedHeaders:KnownProxies or ForwardedHeaders:KnownNetworks (HIKYAKU_FORWARDEDHEADERS_KNOWNPROXIES, HIKYAKU_FORWARDEDHEADERS_KNOWNNETWORKS) in production.")]
    static partial void LogTrustingAllProxies(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarded headers are enabled, but no proxy is trusted, so X-Forwarded-* headers are ignored.")]
    static partial void LogNoTrustedProxies(ILogger logger);
}
