using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class DestinationReadTests(DatabaseEngine engine)
{
    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [OneTimeTearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Shows_a_destination_with_its_secrets_masked()
    {
        var id = await Seed(new Uri("https://receiver.example.com/hooks/abc123?token=s3cret"), "signing-secret", new Dictionary<string, string> { ["X-Api-Key"] = "key-value" });

        var json = await host.Client.GetStringAsync(new Uri($"/api/destinations/{id}", UriKind.Relative));
        var destination = JsonNode.Parse(json)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(destination["type"]!.GetValue<string>(), Is.EqualTo("Webhook"));
            Assert.That(destination["url"]!.GetValue<string>(), Is.EqualTo("https://receiver.example.com/****/****?****"));
            Assert.That(destination["hasSigningSecret"]!.GetValue<bool>(), Is.True);
            Assert.That(destination["headers"]!["X-Api-Key"]!.GetValue<string>(), Is.EqualTo("****"));
            Assert.That(destination["secretsReadable"]!.GetValue<bool>(), Is.True);
            Assert.That(json, Does.Not.Contain("abc123").And.Not.Contain("s3cret").And.Not.Contain("signing-secret").And.Not.Contain("key-value"));
        }
    }

    [Test]
    public async Task Lists_destinations_by_name()
    {
        var name = $"list-{Guid.NewGuid():N}";
        var first = await Seed(new Uri("https://receiver.example.com/a"), name: name + "-a");
        var second = await Seed(new Uri("https://receiver.example.com/b"), name: name + "-b");

        var destinations = await host.Client.GetFromJsonAsync<JsonElement[]>(new Uri("/api/destinations", UriKind.Relative));
        var ids = destinations!.Where(d => d.GetProperty("name").GetString()!.StartsWith(name, StringComparison.Ordinal)).Select(d => d.GetProperty("id").GetGuid());

        Assert.That(ids, Is.EqualTo(new[] { first, second }));
    }

    [Test]
    public async Task Answers_404_for_an_unknown_destination()
    {
        using var response = await host.Client.GetAsync(new Uri($"/api/destinations/{Guid.NewGuid()}", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Flags_secrets_the_key_ring_cannot_decrypt()
    {
        var id = await Seed(new Uri("https://receiver.example.com/a"));
        await host.Use(async db =>
        {
            var destination = await db.Destinations.FindAsync(id);
            destination!.EncryptedUrl = "not-ciphertext";
            return await db.SaveChangesAsync();
        });

        var destination = await host.Client.GetFromJsonAsync<JsonElement>(new Uri($"/api/destinations/{id}", UriKind.Relative));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(destination.GetProperty("secretsReadable").GetBoolean(), Is.False);
            Assert.That(destination.GetProperty("url").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }
    }

    async Task<Guid> Seed(Uri url, string? signingSecret = null, IReadOnlyDictionary<string, string>? headers = null, string? name = null)
    {
        var now = DateTimeOffset.UtcNow;
        var destination = new Destination
        {
            Id = Guid.NewGuid(),
            Name = name ?? $"destination-{Guid.NewGuid():N}",
            Type = DestinationType.Webhook,
            Enabled = true,
            EncryptedUrl = host.Secrets.Protect(url.AbsoluteUri),
            EncryptedSigningSecret = signingSecret is null ? null : host.Secrets.Protect(signingSecret),
            EncryptedHeaders = headers is null ? null : host.Secrets.ProtectHeaders(headers),
            CreatedAt = now,
            UpdatedAt = now,
        };

        await host.Use(db =>
        {
            db.Destinations.Add(destination);
            return db.SaveChangesAsync();
        });

        return destination.Id;
    }
}
