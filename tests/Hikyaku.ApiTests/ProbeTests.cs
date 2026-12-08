using System.Net;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class ProbeTests(DatabaseEngine engine)
{
    static readonly Uri Ready = new("/health/ready", UriKind.Relative);

    [Test]
    public async Task Is_ready_once_started_with_the_database_reachable()
    {
        await using var host = await ApiHost.Start(engine, authenticationEnabled: true, settings: new Dictionary<string, string?> { ["Hikyaku:Authentication:Source"] = "Explicit", ["Hikyaku:Authentication:Authority"] = "https://login.example.com", ["Hikyaku:Authentication:Audience"] = "api://hikyaku" });

        using var response = await host.Client.GetAsync(Ready);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "anonymous, even with authentication on");
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("Healthy"));
        }
    }

    [Test]
    public async Task Isnt_ready_while_the_database_is_unreachable()
    {
        await using var host = await ApiHost.Start(engine, settings: new Dictionary<string, string?> { ["Hikyaku:Database:ConnectionString"] = Unreachable(engine) });

        using var response = await host.Client.GetAsync(Ready);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("Unhealthy"), "the reason isn't shown");
        }
    }

    static string Unreachable(DatabaseEngine engine) => engine == DatabaseEngine.PostgreSQL
        ? "Host=127.0.0.1;Port=1;Database=hikyaku;Username=hikyaku;Password=unused;Timeout=2"
        : "Server=127.0.0.1,1;Database=hikyaku;User Id=hikyaku;Password=unused;Connect Timeout=2;TrustServerCertificate=true";
}
