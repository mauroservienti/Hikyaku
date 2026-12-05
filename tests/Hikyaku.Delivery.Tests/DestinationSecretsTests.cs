using Microsoft.AspNetCore.DataProtection;
using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class DestinationSecretsTests
{
    readonly DestinationSecrets secrets = new(new EphemeralDataProtectionProvider());

    [Test]
    public void Round_trips_a_secret_without_storing_it_in_clear()
    {
        const string url = "https://hooks.zapier.com/hooks/catch/123/abc/";

        var ciphertext = secrets.Protect(url);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ciphertext, Does.Not.Contain("zapier"));
            Assert.That(secrets.Unprotect(ciphertext), Is.EqualTo(url));
        }
    }

    [Test]
    public void Round_trips_headers() =>
        Assert.That(secrets.UnprotectHeaders(secrets.ProtectHeaders(new Dictionary<string, string> { ["Authorization"] = "Bearer t" }))["Authorization"], Is.EqualTo("Bearer t"));

    [Test]
    public void Treats_missing_headers_as_none() =>
        Assert.That(secrets.UnprotectHeaders(null), Is.Empty);

    [Test]
    public void Refuses_ciphertext_from_another_key_ring() =>
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() =>
            new DestinationSecrets(new EphemeralDataProtectionProvider()).Unprotect(secrets.Protect("x")));
}
