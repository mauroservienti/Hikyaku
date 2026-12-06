using Hikyaku.Configuration;
using NUnit.Framework;

namespace Hikyaku.Tests.Configuration;

public class SignInScopesTests
{
    [TestCase("""["api://hikyaku/api.access","api://hikyaku/other"]""", new[] { "api://hikyaku/api.access", "api://hikyaku/other" })]
    [TestCase("api://hikyaku/api.access  api://hikyaku/other", new[] { "api://hikyaku/api.access", "api://hikyaku/other" })]
    [TestCase("", new string[0])]
    public void Reads_API_scopes_as_ServicePulse_does(string value, string[] expected) =>
        Assert.That(SignInScopes.ParseApiScopes(value), Is.EqualTo(expected));

    [TestCase("""["api://hikyaku/api.access",""")]
    [TestCase("""["api://hikyaku/api.access", ""]""")]
    [TestCase("""[1]""")]
    public void Refuses_a_broken_JSON_array(string value) =>
        Assert.That(SignInScopes.ParseApiScopes(value), Is.Null);

    [Test]
    public void Composes_scopes_as_ServiceControl_does()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SignInScopes.Compose("""["api://test-audience/.default"]""", offlineAccess: true), Is.EqualTo("api://test-audience/.default openid profile email offline_access"));
            Assert.That(SignInScopes.Compose("""["api://test-audience/.default"]""", offlineAccess: false), Is.EqualTo("api://test-audience/.default openid profile email"));
            Assert.That(SignInScopes.Compose(null, offlineAccess: true), Is.EqualTo("openid profile email offline_access"));
        }
    }
}
