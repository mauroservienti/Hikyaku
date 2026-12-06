using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Hikyaku on the SQL Server transport, configured with ServiceControl's transport type and connection string
/// options, see docs/design.md section 4.4. Storage is in the same database, as the design allows.
/// </summary>
[TestFixture(DatabaseEngine.SQLServer)]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class SqlServerTransportTests(DatabaseEngine engine)
{
    AcceptanceScenario? scenario;

    [TearDown]
    public async Task TearDown()
    {
        if (scenario is not null)
        {
            await scenario.DisposeAsync();
        }
    }

    [Test]
    public async Task Delivers_an_event_published_on_SQL_Server()
    {
        scenario = await AcceptanceScenario.Start(engine, transport: TestTransport.SQLServer);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(DeliveryTests.MessageFailed(Guid.NewGuid().ToString()));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Count > 0);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Single().Outcome, Is.EqualTo(DeliveryOutcome.Delivered));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Retries_with_SQL_Servers_delayed_delivery()
    {
        scenario = await AcceptanceScenario.Start(engine, transport: TestTransport.SQLServer);
        var url = scenario.Receiver.UrlFor(503);
        await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(DeliveryTests.MessageFailed(Guid.NewGuid().ToString()));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Any(entry => entry.Outcome == DeliveryOutcome.Exhausted));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Single(entry => entry.Outcome == DeliveryOutcome.Exhausted).Attempt, Is.EqualTo(6));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(6));
            Assert.That(await scenario.ErrorQueueEntries(), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Unsubscribes_from_ServiceControls_events()
    {
        scenario = await AcceptanceScenario.Start(engine, transport: TestTransport.SQLServer);
        var subscribed = await TestDatabases.SubscribedTopics(scenario.ConnectionString, "Hikyaku");

        var (exitCode, output) = await scenario.Unsubscribe();
        var unsubscribed = await TestDatabases.SubscribedTopics(scenario.ConnectionString, "Hikyaku");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(subscribed, Has.Some.Contains("MessageFailed"), "subscribed at startup");
            Assert.That(unsubscribed, Is.Empty, output);
        }
    }
}
