using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Messaging;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class DestinationWriteTests(DatabaseEngine engine)
{
    static readonly Uri Destinations = new("/api/destinations", UriKind.Relative);

    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [OneTimeTearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Creates_a_webhook_with_its_secrets_encrypted()
    {
        using var response = await host.Client.PostAsJsonAsync(Destinations, Webhook(signingSecret: "signing-secret", headers: new() { ["X-Api-Key"] = "key-value" }));
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();
        var stored = await Stored(id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(response.Headers.Location?.ToString(), Does.EndWith($"/api/destinations/{id}"));
            Assert.That(created.GetProperty("url").GetString(), Is.EqualTo("https://receiver.example.com/****/****"));
            Assert.That(host.Secrets.Unprotect(stored.EncryptedUrl), Is.EqualTo("https://receiver.example.com/hooks/s3cret"));
            Assert.That(host.Secrets.Unprotect(stored.EncryptedSigningSecret!), Is.EqualTo("signing-secret"));
            Assert.That(host.Secrets.UnprotectHeaders(stored.EncryptedHeaders), Is.EqualTo(new Dictionary<string, string> { ["X-Api-Key"] = "key-value" }));
            Assert.That(await Audit(id), Is.EqualTo(new[] { (AuditAction.Created, "name,type,enabled,includeExceptionText,url,signingSecret,headers") }));
        }
    }

    [Test]
    public async Task Creates_a_Zapier_destination()
    {
        using var response = await host.Client.PostAsJsonAsync(Destinations, new { name = Name(), type = "Zapier", url = "https://hooks.zapier.com/hooks/catch/1/abc/" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    [TestCase("""{"type":"Webhook","url":"https://receiver.example.com/"}""", "name")]
    [TestCase("""{"name":"x","url":"https://receiver.example.com/"}""", "type")]
    [TestCase("""{"name":"x","type":"Webhook"}""", "url")]
    [TestCase("""{"name":"x","type":"Webhook","url":"http://receiver.example.com/"}""", "url")]
    [TestCase("""{"name":"x","type":"Webhook","url":"/relative"}""", "url")]
    [TestCase("""{"name":"x","type":"Zapier","url":"https://receiver.example.com/"}""", "url")]
    [TestCase("""{"name":"x","type":"Zapier","url":"https://hooks.zapier.com/hooks/catch/1/a/","signingSecret":"s"}""", "signingSecret")]
    [TestCase("""{"name":"x","type":"Zapier","url":"https://hooks.zapier.com/hooks/catch/1/a/","headers":{"X-A":"1"}}""", "headers")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","headers":{"Idempotency-Key":"1"}}""", "headers")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","headers":{"Bad Name":"1"}}""", "headers")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","headers":{"X-A":"1\r\nX-B: 2"}}""", "headers")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","headers":{"X-A":null}}""", "headers")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"window":"00:10:00"}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":0,"window":"00:10:00"}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":20}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":20,"window":"2.00:00:00"}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":20,"window":"00:00:00.500"}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":20,"window":"00:10:00","maxDelay":"8.00:00:00"}}""", "rateLimit")]
    [TestCase("""{"name":"x","type":"Webhook","url":"https://receiver.example.com/","rateLimit":{"count":20,"window":"00:10:00","mode":"Suppress","maxDelay":"01:00:00"}}""", "rateLimit")]
    public async Task Rejects_an_invalid_destination(string body, string field)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync(Destinations, content);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(problem.GetProperty("errors").TryGetProperty(field, out _), Is.True, problem.ToString());
        }
    }

    [Test]
    public async Task Defaults_the_rate_limit_mode_by_type()
    {
        var limit = new { count = 20, window = "00:10:00" };
        var zapier = await Create(new { name = Name(), type = "Zapier", url = "https://hooks.zapier.com/hooks/catch/1/abc/", rateLimit = limit });
        var webhook = await Create(Webhook().With("rateLimit", limit));

        using (Assert.EnterMultipleScope())
        {
            Assert.That((await Stored(zapier)).RateLimit, Is.EqualTo(new RateLimit(20, TimeSpan.FromMinutes(10), RateLimitMode.Suppress, null)));
            Assert.That((await Stored(webhook)).RateLimit, Is.EqualTo(new RateLimit(20, TimeSpan.FromMinutes(10), RateLimitMode.Throttle, TimeSpan.FromHours(24))));
            Assert.That((await Audit(webhook))[0], Is.EqualTo((AuditAction.Created, "name,type,enabled,includeExceptionText,rateLimit,url")));
        }
    }

    [Test]
    public async Task Shows_changes_and_removes_the_rate_limit()
    {
        var name = Name();
        var id = await Create(Webhook(name).With("rateLimit", new { count = 20, window = "00:10:00", mode = "Throttle", maxDelay = "02:00:00" }));
        var path = new Uri($"/api/destinations/{id}", UriKind.Relative);

        var shown = (await host.Client.GetFromJsonAsync<JsonElement>(path)).GetProperty("rateLimit");
        using var changed = await host.Client.PutAsJsonAsync(path, new { name, type = "Webhook", rateLimit = new { count = 5, window = "00:01:00", mode = "Suppress" } });
        var afterChange = (await Stored(id)).RateLimit;
        using var removed = await host.Client.PutAsJsonAsync(path, new { name, type = "Webhook" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shown.GetProperty("count").GetInt32(), Is.EqualTo(20));
            Assert.That(shown.GetProperty("window").GetString(), Is.EqualTo("00:10:00"));
            Assert.That(shown.GetProperty("mode").GetString(), Is.EqualTo("Throttle"));
            Assert.That(shown.GetProperty("maxDelay").GetString(), Is.EqualTo("02:00:00"));
            Assert.That(afterChange, Is.EqualTo(new RateLimit(5, TimeSpan.FromMinutes(1), RateLimitMode.Suppress, null)));
            Assert.That((await Stored(id)).RateLimit, Is.Null);
            Assert.That((await Audit(id)).Skip(1).Select(entry => entry.Fields), Is.EqualTo(new[] { "rateLimit", "rateLimit" }));
        }
    }

    [Test]
    public async Task Refuses_a_name_that_is_taken()
    {
        var name = Name();
        using var first = await host.Client.PostAsJsonAsync(Destinations, Webhook(name));
        using var second = await host.Client.PostAsJsonAsync(Destinations, Webhook(name));

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task Keeps_the_secrets_an_update_leaves_out()
    {
        var id = await Create(Webhook(signingSecret: "signing-secret", headers: new() { ["X-Api-Key"] = "key-value" }));

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), new
        {
            name = Name(),
            type = "Webhook",
            headers = new Dictionary<string, string?> { ["X-Api-Key"] = null, ["X-Tenant"] = "ops" },
        });
        var stored = await Stored(id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(host.Secrets.Unprotect(stored.EncryptedUrl), Is.EqualTo("https://receiver.example.com/hooks/s3cret"));
            Assert.That(host.Secrets.Unprotect(stored.EncryptedSigningSecret!), Is.EqualTo("signing-secret"));
            Assert.That(host.Secrets.UnprotectHeaders(stored.EncryptedHeaders), Is.EqualTo(new Dictionary<string, string> { ["X-Api-Key"] = "key-value", ["X-Tenant"] = "ops" }));
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Updated, "name,headers")));
        }
    }

    [Test]
    public async Task Removes_the_signing_secret_when_it_is_empty()
    {
        var name = Name();
        var id = await Create(Webhook(name, signingSecret: "signing-secret"));

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), new { name, type = "Webhook", signingSecret = "" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Stored(id)).EncryptedSigningSecret, Is.Null);
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Updated, "signingSecret")));
        }
    }

    [Test]
    public async Task Records_nothing_for_an_update_that_changes_nothing()
    {
        var request = Webhook(signingSecret: "signing-secret", headers: new() { ["X-Api-Key"] = "key-value" });
        var id = await Create(request);

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), request);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Audit(id), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Checks_the_stored_URL_against_a_new_type()
    {
        var name = Name();
        var id = await Create(Webhook(name));

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), new { name, type = "Zapier" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Drops_webhook_settings_when_switching_to_Zapier()
    {
        var name = Name();
        var id = await Create(Webhook(name, signingSecret: "signing-secret", headers: new() { ["X-Api-Key"] = "key-value" }));

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/destinations/{id}", UriKind.Relative), new { name, type = "Zapier", url = "https://hooks.zapier.com/hooks/catch/1/abc/" });
        var stored = await Stored(id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(stored.EncryptedSigningSecret, Is.Null);
            Assert.That(stored.EncryptedHeaders, Is.Null);
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Updated, "type,url,signingSecret,headers")));
        }
    }

    [Test]
    public async Task Deletes_a_destination_with_its_rules()
    {
        var id = await Create(Webhook());
        await host.Use(db =>
        {
            db.Rules.Add(new Rule { Id = Guid.NewGuid(), DestinationId = id, Enabled = true, EventTypes = ["MessageFailed"] });
            return db.SaveChangesAsync();
        });

        using var response = await host.Client.DeleteAsync(new Uri($"/api/destinations/{id}", UriKind.Relative));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(await host.Use(db => db.Destinations.AnyAsync(d => d.Id == id)), Is.False);
            Assert.That(await host.Use(db => db.Rules.AnyAsync(r => r.DestinationId == id)), Is.False);
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Deleted, "")));
        }
    }

    [Test]
    public async Task Answers_404_when_changing_an_unknown_destination()
    {
        var unknown = new Uri($"/api/destinations/{Guid.NewGuid()}", UriKind.Relative);
        using var update = await host.Client.PutAsJsonAsync(unknown, Webhook());
        using var delete = await host.Client.DeleteAsync(unknown);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(update.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(delete.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }

    [Test]
    public async Task Refreshes_the_rules_the_fan_out_uses()
    {
        var cache = host.Services.GetRequiredService<RuleCache>();
        await cache.Get();

        var id = await Create(Webhook());

        Assert.That((await cache.Get()).Select(destination => destination.DestinationId), Does.Contain(id));
    }

    static string Name() => $"destination-{Guid.NewGuid():N}";

    static Dictionary<string, object?> Webhook(string? name = null, string? signingSecret = null, Dictionary<string, string?>? headers = null) => new()
    {
        ["name"] = name ?? Name(),
        ["type"] = "Webhook",
        ["url"] = "https://receiver.example.com/hooks/s3cret",
        ["signingSecret"] = signingSecret,
        ["headers"] = headers,
    };

    async Task<Guid> Create(object request)
    {
        using var response = await host.Client.PostAsJsonAsync(Destinations, request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    Task<Destination> Stored(Guid id) => host.Use(db => db.Destinations.AsNoTracking().SingleAsync(d => d.Id == id));

    async Task<List<(AuditAction Action, string Fields)>> Audit(Guid id)
    {
        var entries = await host.Use(db => db.AuditLog.AsNoTracking().Where(e => e.EntityId == id.ToString()).OrderBy(e => e.Id).ToListAsync());
        return [.. entries.Select(e => (e.Action, string.Join(',', e.ChangedFields)))];
    }
}

static class RequestBody
{
    public static Dictionary<string, object?> With(this Dictionary<string, object?> body, string key, object? value) => new(body) { [key] = value };
}
