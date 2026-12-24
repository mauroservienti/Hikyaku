using System.Text.Json;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// Hikyaku's own notifications when ServiceControl stops answering and answers again, see docs/design.md section 3.7.
/// The health check runs every 30 seconds, so each step takes up to that long.
/// </summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class ServiceControlReachabilityTests(DatabaseEngine engine)
{
    static readonly string[] EventTypes = ["ServiceControlUnreachable", "ServiceControlRestored"];

    AcceptanceScenario? scenario;
    StubServiceControl? serviceControl;

    [TearDown]
    public async Task TearDown()
    {
        if (scenario is not null)
        {
            await scenario.DisposeAsync();
        }

        if (serviceControl is not null)
        {
            await serviceControl.DisposeAsync();
        }
    }

    [Test]
    public async Task Notifies_when_ServiceControl_stops_answering_and_when_it_answers_again()
    {
        serviceControl = await StubServiceControl.Start();
        scenario = await AcceptanceScenario.Start(engine, settings: new Dictionary<string, string>
        {
            ["HIKYAKU_SERVICECONTROL_URL"] = serviceControl.Url.AbsoluteUri,
            ["HIKYAKU_HEALTH_SERVICECONTROLUNREACHABLEAFTER"] = "00:00:00",
        });
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, EventTypes);

        await serviceControl.Stop();
        await scenario.WaitForDeliveryLog(entries => entries.Count >= 1);
        await serviceControl.Restart();
        await scenario.WaitForDeliveryLog(entries => entries.Count >= 2);
        await scenario.WaitUntilIdle();

        var payloads = scenario.Receiver.RequestsTo(url).Select(request => JsonDocument.Parse(request.Body).RootElement).ToList();
        var log = await scenario.DeliveryLog();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Select(entry => entry.Outcome), Is.All.EqualTo(DeliveryOutcome.Delivered));
            Assert.That(payloads.Select(payload => payload.GetProperty("eventType").GetString()), Is.EqualTo(EventTypes), "answering at startup isn't a recovery, and each state is notified once");
            Assert.That(payloads.Select(payload => payload.GetProperty("serviceControlUrl").GetString()), Is.All.EqualTo(serviceControl.Url.AbsoluteUri));
            Assert.That(payloads[0].GetProperty("title").GetString(), Is.EqualTo("ServiceControl isn't answering"));
        }
    }
}
