using System.Net;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

/// <summary>The UI's files and the security headers, see docs/design.md sections 5.8 and 8.</summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
public class SpaHostingTests(DatabaseEngine engine)
{
    const string IndexHtml = "<!doctype html><title>Hikyaku</title>";

    readonly string webRoot = Path.Combine(Path.GetTempPath(), "hikyaku-api-tests", "wwwroot-" + Guid.NewGuid().ToString("N"));
    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), IndexHtml);
        await File.WriteAllTextAsync(Path.Combine(webRoot, "assets", "index-abc123.js"), "console.log('hikyaku')");

        host = await ApiHost.Start(engine, authenticationEnabled: true, settings: new Dictionary<string, string?>
        {
            ["webroot"] = webRoot,
            ["Hikyaku:Authentication:Source"] = "Explicit",
            ["Hikyaku:Authentication:Authority"] = "https://login.example.com/tenant/v2.0",
            ["Hikyaku:Authentication:Audience"] = "api://hikyaku",
        });
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        await host.DisposeAsync();
        Directory.Delete(webRoot, recursive: true);
    }

    [TestCase("/")]
    [TestCase("/destinations")]
    [TestCase("/destinations/0f8fad5b-d9cb-469f-a165-70867728950e")]
    public async Task Serves_the_UI_for_its_routes_without_a_token(string path)
    {
        using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo(IndexHtml));
            Assert.That(response.Headers.CacheControl?.NoCache, Is.True, "a new release is picked up at once");
        }
    }

    [Test]
    public async Task Caches_hashed_assets_for_good()
    {
        using var response = await host.Client.GetAsync(new Uri("/assets/index-abc123.js", UriKind.Relative));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.ToString(), Does.Contain("immutable"));
        }
    }

    [TestCase("/api/no-such-endpoint")]
    [TestCase("/health/no-such-probe")]
    [TestCase("/assets/missing.js")]
    public async Task Answers_404_for_unknown_api_paths_and_files(string path)
    {
        using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Still_requires_a_token_for_the_API()
    {
        using var response = await host.Client.GetAsync(new Uri("/api/destinations", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("/")]
    [TestCase("/api/auth/configuration")]
    public async Task Sets_the_security_headers(string path)
    {
        using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative));
        var policy = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(policy, Does.Contain("default-src 'self'"));
            Assert.That(policy, Does.Contain("connect-src 'self' https://login.example.com"), "token requests go to the identity provider");
            Assert.That(policy, Does.Contain("frame-src 'self' https://login.example.com"), "silent renewal uses a hidden frame");
            Assert.That(policy, Does.Contain("frame-ancestors 'self'"), "other sites can't frame Hikyaku, but the renewal frame can load");
            Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }));
            Assert.That(response.Headers.GetValues("Referrer-Policy"), Is.EqualTo(new[] { "no-referrer" }));
        }
    }
}
