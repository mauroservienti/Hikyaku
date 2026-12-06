using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hikyaku.Delivery;
using Hikyaku.Messaging;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Hikyaku.ApiTests;

[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class RuleTests(DatabaseEngine engine)
{
    static readonly Uri Rules = new("/api/rules", UriKind.Relative);

    ApiHost host = null!;

    [OneTimeSetUp]
    public async Task Start() => host = await ApiHost.Start(engine);

    [OneTimeTearDown]
    public async Task Stop() => await host.DisposeAsync();

    [Test]
    public async Task Creates_a_rule()
    {
        var destination = await CreateDestination();

        using var response = await host.Client.PostAsJsonAsync(Rules, new
        {
            destinationId = destination,
            eventTypes = new[] { "MessageFailed", "HeartbeatStopped", "MessageFailed" },
            endpointPattern = " Sales.* ",
            minimumSeverity = "warning",
        });
        var rule = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = rule.GetProperty("id").GetGuid();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(response.Headers.Location?.ToString(), Does.EndWith($"/api/rules/{id}"));
            Assert.That(rule.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(rule.GetProperty("eventTypes").EnumerateArray().Select(type => type.GetString()), Is.EqualTo(new[] { "MessageFailed", "HeartbeatStopped" }));
            Assert.That(rule.GetProperty("endpointPattern").GetString(), Is.EqualTo("Sales.*"));
            Assert.That(rule.GetProperty("minimumSeverity").GetString(), Is.EqualTo("Warning"));
            Assert.That(await Audit(id), Is.EqualTo(new[] { (AuditAction.Created, "destinationId,enabled,eventTypes,endpointPattern,minimumSeverity") }));
        }
    }

    [TestCase(null, new[] { "MessageFailed" }, null, "destinationId")]
    [TestCase("unknown", new[] { "MessageFailed" }, null, "destinationId")]
    [TestCase("existing", new string[0], null, "eventTypes")]
    [TestCase("existing", new[] { "MessageFailed", "SomethingElse" }, null, "eventTypes")]
    [TestCase("existing", new[] { "MessageFailed" }, "Critical", "minimumSeverity")]
    [TestCase("existing", new[] { "MessageFailed" }, "40", "minimumSeverity")]
    public async Task Rejects_an_invalid_rule(string? destination, string[] eventTypes, string? minimumSeverity, string field)
    {
        Guid? destinationId = destination switch
        {
            "existing" => await CreateDestination(),
            "unknown" => Guid.NewGuid(),
            _ => null,
        };

        using var response = await host.Client.PostAsJsonAsync(Rules, new { destinationId, eventTypes, minimumSeverity });
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(problem.GetProperty("errors").TryGetProperty(field, out _), Is.True, problem.ToString());
        }
    }

    [Test]
    public async Task Lists_the_rules_of_a_destination()
    {
        var destination = await CreateDestination();
        var first = await CreateRule(destination, "MessageFailed");
        var second = await CreateRule(destination, "HeartbeatStopped");
        await CreateRule(await CreateDestination(), "MessageFailed");

        var rules = await host.Client.GetFromJsonAsync<JsonElement[]>(new Uri($"/api/rules?destination={destination}", UriKind.Relative));

        Assert.That(rules!.Select(rule => rule.GetProperty("id").GetGuid()), Is.EquivalentTo(new[] { first, second }));
    }

    [Test]
    public async Task Updates_a_rule_and_records_what_changed()
    {
        var destination = await CreateDestination();
        var id = await CreateRule(destination, "MessageFailed");

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/rules/{id}", UriKind.Relative), new { destinationId = destination, enabled = false, eventTypes = new[] { "MessageFailed" }, endpointPattern = "Sales" });
        var rule = await response.Content.ReadFromJsonAsync<JsonElement>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(rule.GetProperty("enabled").GetBoolean(), Is.False);
            Assert.That(rule.GetProperty("endpointPattern").GetString(), Is.EqualTo("Sales"));
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Updated, "enabled,endpointPattern")));
        }
    }

    [Test]
    public async Task Records_nothing_for_an_update_that_changes_nothing()
    {
        var destination = await CreateDestination();
        var id = await CreateRule(destination, "MessageFailed");

        using var response = await host.Client.PutAsJsonAsync(new Uri($"/api/rules/{id}", UriKind.Relative), new { destinationId = destination, eventTypes = new[] { "MessageFailed" } });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await Audit(id), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Deletes_a_rule()
    {
        var id = await CreateRule(await CreateDestination(), "MessageFailed");

        using var response = await host.Client.DeleteAsync(new Uri($"/api/rules/{id}", UriKind.Relative));
        using var get = await host.Client.GetAsync(new Uri($"/api/rules/{id}", UriKind.Relative));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(get.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await Audit(id))[^1], Is.EqualTo((AuditAction.Deleted, "")));
        }
    }

    [Test]
    public async Task Answers_404_when_changing_an_unknown_rule()
    {
        var unknown = new Uri($"/api/rules/{Guid.NewGuid()}", UriKind.Relative);
        using var update = await host.Client.PutAsJsonAsync(unknown, new { destinationId = await CreateDestination(), eventTypes = new[] { "MessageFailed" } });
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
        var destination = await CreateDestination();
        var cache = host.Services.GetRequiredService<RuleCache>();
        await cache.Get();

        var id = await CreateRule(destination, "HeartbeatStopped");
        var matched = RuleMatcher.Match(new Notification { EventType = "HeartbeatStopped", Severity = Severity.Error }, await cache.Get());

        Assert.That(matched, Does.Contain(destination));

        using (await host.Client.PutAsJsonAsync(new Uri($"/api/rules/{id}", UriKind.Relative), new { destinationId = destination, enabled = false, eventTypes = new[] { "HeartbeatStopped" } }))
        {
        }

        matched = RuleMatcher.Match(new Notification { EventType = "HeartbeatStopped", Severity = Severity.Error }, await cache.Get());
        Assert.That(matched, Does.Not.Contain(destination));
    }

    async Task<Guid> CreateDestination()
    {
        using var response = await host.Client.PostAsJsonAsync(new Uri("/api/destinations", UriKind.Relative), new { name = $"destination-{Guid.NewGuid():N}", type = "Webhook", url = "https://receiver.example.com/hooks/s3cret" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    async Task<Guid> CreateRule(Guid destination, string eventType)
    {
        using var response = await host.Client.PostAsJsonAsync(Rules, new { destinationId = destination, eventTypes = new[] { eventType } });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    async Task<List<(AuditAction Action, string Fields)>> Audit(Guid id)
    {
        var entries = await host.Use(db => db.AuditLog.AsNoTracking().Where(e => e.EntityId == id.ToString()).OrderBy(e => e.Id).ToListAsync());
        return [.. entries.Select(e => (e.Action, string.Join(',', e.ChangedFields)))];
    }
}
