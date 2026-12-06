using Hikyaku.Api;
using NUnit.Framework;

namespace Hikyaku.Tests.Api;

public class SecretMaskTests
{
    [TestCase("https://hooks.zapier.com/hooks/catch/123456/abcdef/", "https://hooks.zapier.com/hooks/catch/****/****/")]
    [TestCase("https://receiver.example.com/webhooks/s3cret", "https://receiver.example.com/****/****")]
    [TestCase("https://receiver.example.com:8443/in?token=s3cret#x", "https://receiver.example.com:8443/****?****")]
    [TestCase("https://receiver.example.com/", "https://receiver.example.com/")]
    [TestCase("https://receiver.example.com/hooks/catch/1", "https://receiver.example.com/****/****/****")]
    public void Hides_the_path_and_query(string url, string expected) =>
        Assert.That(SecretMask.Url(new Uri(url)), Is.EqualTo(expected));

    [Test]
    public void Never_shows_credentials() =>
        Assert.That(SecretMask.Url(new Uri("https://user:password@receiver.example.com/")), Is.EqualTo("https://receiver.example.com/"));
}
