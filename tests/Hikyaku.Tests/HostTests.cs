using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;

namespace Hikyaku.Tests;

public class HostTests
{
    [Test]
    public async Task Health_endpoint_returns_ok()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Hikyaku:TransportType", "LearningTransport");
            builder.UseSetting("Hikyaku:IncludeLearningTransport", "true");
            builder.UseSetting("Hikyaku:ConnectionString", Path.Combine(Path.GetTempPath(), "hikyaku-host-tests"));
            builder.UseSetting("Hikyaku:StorageType", "PostgreSQL");
            builder.UseSetting("Hikyaku:Database:ConnectionString", "Host=localhost");
            builder.UseSetting("Hikyaku:Authentication:Enabled", "false");
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }
}
