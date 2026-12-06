using System.Net;
using Hikyaku.Configuration;
using Hikyaku.Hosting;
using NUnit.Framework;

namespace Hikyaku.Tests.Hosting;

/// <summary>ServiceControl's forwarded headers settings, see docs/design.md section 5.8.</summary>
public class ReverseProxyTests
{
    [Test]
    public void Trusts_every_proxy_in_the_chain_by_default()
    {
        var options = ReverseProxy.Options(new ForwardedHeadersSettings());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(options.KnownProxies, Is.Empty);
            Assert.That(options.KnownIPNetworks, Is.Empty);
            Assert.That(options.ForwardLimit, Is.Null);
        }
    }

    [Test]
    public void Trusts_only_the_listed_proxies_and_networks()
    {
        var settings = new ForwardedHeadersSettings { KnownProxies = "10.0.0.5; 10.0.0.6", KnownNetworks = "172.16.0.0/12" };

        var options = ReverseProxy.Options(settings);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.TrustsAllProxies, Is.False, "listing proxies turns trust-all off, as in ServiceControl");
            Assert.That(options.KnownProxies, Is.EquivalentTo(new[] { IPAddress.Parse("10.0.0.5"), IPAddress.Parse("10.0.0.6") }));
            Assert.That(options.KnownIPNetworks.Select(network => network.ToString()), Is.EquivalentTo(new[] { "172.16.0.0/12" }));
            Assert.That(options.ForwardLimit, Is.EqualTo(1));
        }
    }

    [Test]
    public void Trusts_no_proxy_when_trust_all_is_off_and_none_is_listed()
    {
        var options = ReverseProxy.Options(new ForwardedHeadersSettings { TrustAllProxies = false });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(options.KnownProxies, Is.Empty, "not even loopback, which ASP.NET Core trusts by default");
            Assert.That(options.KnownIPNetworks, Is.Empty);
            Assert.That(options.ForwardLimit, Is.EqualTo(1));
        }
    }
}
