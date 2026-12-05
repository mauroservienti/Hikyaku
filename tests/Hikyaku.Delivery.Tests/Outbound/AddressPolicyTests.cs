using System.Net;
using Hikyaku.Delivery.Outbound;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests.Outbound;

public class AddressPolicyTests
{
    [TestCase("127.0.0.1")]
    [TestCase("10.1.2.3")]
    [TestCase("172.16.0.1")]
    [TestCase("172.31.255.255")]
    [TestCase("192.168.1.1")]
    [TestCase("169.254.169.254")]
    [TestCase("100.64.0.1")]
    [TestCase("0.0.0.0")]
    [TestCase("224.0.0.1")]
    [TestCase("255.255.255.255")]
    [TestCase("::")]
    [TestCase("::1")]
    [TestCase("fd00::1")]
    [TestCase("fe80::1")]
    [TestCase("ff02::1")]
    [TestCase("::ffff:127.0.0.1")]
    [TestCase("::ffff:169.254.169.254")]
    public void Refuses_internal_addresses(string address) =>
        Assert.That(new AddressPolicy([]).IsAllowed(IPAddress.Parse(address)), Is.False);

    [TestCase("8.8.8.8")]
    [TestCase("172.32.0.1")]
    [TestCase("2606:4700:4700::1111")]
    [TestCase("::ffff:8.8.8.8")]
    public void Allows_public_addresses(string address) =>
        Assert.That(new AddressPolicy([]).IsAllowed(IPAddress.Parse(address)), Is.True);

    [Test]
    public void Allows_internal_addresses_in_an_allowed_network()
    {
        var policy = new AddressPolicy([IPNetwork.Parse("10.20.0.0/16")]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(policy.IsAllowed(IPAddress.Parse("10.20.1.5")), Is.True);
            Assert.That(policy.IsAllowed(IPAddress.Parse("10.21.1.5")), Is.False);
        }
    }
}
