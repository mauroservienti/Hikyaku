using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Hikyaku on RabbitMQ, configured with ServiceControl's transport type and connection string options, see
/// docs/design.md section 4.4. Setup mode creates the queues and the delayed-delivery infrastructure on the broker.
/// </summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class RabbitMQTests(DatabaseEngine engine)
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
    public async Task Delivers_an_event_published_on_RabbitMQ()
    {
        scenario = await AcceptanceScenario.Start(engine, transport: TestTransport.RabbitMQ);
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
    public async Task Retries_with_RabbitMQs_delayed_delivery()
    {
        scenario = await AcceptanceScenario.Start(engine, transport: TestTransport.RabbitMQ);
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
}
