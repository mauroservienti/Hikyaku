using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Storage;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class AuditLogTests(DatabaseEngine engine)
{
    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [OneTimeTearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Shows_who_changed_what()
    {
        var id = await CreateDestination();
        using (var update = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), new { name = $"renamed-{Guid.NewGuid():N}", type = "Webhook" }))
        {
            update.EnsureSuccessStatusCode();
        }

        var page = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/audit-log?entityId={id}", UriKind.Relative));
        var entries = page.GetProperty("entries").EnumerateArray().ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(entries.Select(e => e.GetProperty("action").GetString()), Is.EqualTo(new[] { "Updated", "Created" }));
            Assert.That(entries[0].GetProperty("entityType").GetString(), Is.EqualTo("Destination"));
            Assert.That(entries[0].GetProperty("subjectId").GetString(), Is.EqualTo("anonymous"));
            Assert.That(entries[0].GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()), Is.EqualTo(new[] { "name" }));
            Assert.That(page.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    [Test]
    public async Task Pages_from_the_newest_entry()
    {
        for (var i = 0; i < 5; i++)
        {
            await CreateDestination();
        }

        var first = await host.Client.GetFromJsonAsync<JsonElement>(new Uri("/api/audit-log?limit=2", UriKind.Relative));
        var next = first.GetProperty("next").GetInt64();
        var second = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/audit-log?limit=2&before={next}", UriKind.Relative));

        var ids = first.GetProperty("entries").EnumerateArray().Concat(second.GetProperty("entries").EnumerateArray()).Select(e => e.GetProperty("id").GetInt64()).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ids, Has.Count.EqualTo(4));
            Assert.That(ids, Is.Ordered.Descending);
            Assert.That(ids, Is.Unique);
        }
    }

    [TestCase(0)]
    [TestCase(501)]
    public async Task Rejects_a_limit_out_of_range(int limit)
    {
        using var response = await host.Client.GetAsync(new Uri($"/api/audit-log?limit={limit}", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    async Task<Guid> CreateDestination()
    {
        using var response = await host.Client.PostAsJsonAsync(new Uri("/api/destinations", UriKind.Relative), new { name = $"destination-{Guid.NewGuid():N}", type = "Webhook", url = "https://receiver.example.com/hooks/s3cret" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
