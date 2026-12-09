using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hikyaku.Delivery.Payload;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.AcceptanceTests;

/// <summary>
/// End-to-end delivery: ServiceControl events in, HTTP requests out, with Hikyaku running as it does in production.
/// </summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class DeliveryTests(DatabaseEngine engine)
{
    const string SigningSecret = "acceptance-signing-secret";
    const string ApiKey = "acceptance-api-key";

    AcceptanceScenario? scenario;

    [TearDown]
    public async Task TearDown()
    {
        if (scenario is null)
        {
            return;
        }

        try
        {
            // Destination URLs and secrets must never be logged, see docs/design.md section 5.4
            var output = scenario.Hikyaku.Output;
            // Not followed by a digit: 127.0.0.1:5123 must not match Hikyaku's own 127.0.0.1:51234
            Assert.That(output, Does.Not.Match(Regex.Escape(scenario.Receiver.BaseAddress.Authority) + @"(?!\d)"));
            Assert.That(output, Does.Not.Contain(SigningSecret));
            Assert.That(output, Does.Not.Contain(ApiKey));
        }
        finally
        {
            await scenario.DisposeAsync();
        }
    }

    [Test]
    public async Task Delivers_a_failed_message_to_a_webhook()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        var destinationId = await scenario.AddWebhook(url, ["MessageFailed"], SigningSecret, new Dictionary<string, string> { ["X-Api-Key"] = ApiKey });
        var failedMessageId = Guid.NewGuid().ToString();

        await scenario.Publish(MessageFailed(failedMessageId));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        var request = scenario.Receiver.RequestsTo(url).Single();
        using var payload = JsonDocument.Parse(request.Body);
        var root = payload.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log, Has.Count.EqualTo(1));
            Assert.That(log[0].Outcome, Is.EqualTo(DeliveryOutcome.Delivered));
            Assert.That(log[0].DestinationId, Is.EqualTo(destinationId));
            Assert.That(log[0].Attempt, Is.EqualTo(1));
            Assert.That(log[0].HttpStatus, Is.EqualTo(204));

            Assert.That(request.Headers[DeliveryRequest.IdempotencyKeyHeader], Is.EqualTo(log[0].NotificationId.ToString()));
            Assert.That(request.Headers["X-Api-Key"], Is.EqualTo(ApiKey));
            var timestamp = request.Headers[DeliveryRequest.TimestampHeader];
            Assert.That(request.Headers[DeliveryRequest.SignatureHeader], Is.EqualTo($"v1={DeliveryRequest.Sign(SigningSecret, timestamp, Encoding.UTF8.GetBytes(request.Body))}"));

            Assert.That(root.GetProperty("eventType").GetString(), Is.EqualTo("MessageFailed"));
            Assert.That(root.GetProperty("notificationId").GetGuid(), Is.EqualTo(log[0].NotificationId));
            Assert.That(root.GetProperty("failedMessageId").GetString(), Is.EqualTo(failedMessageId));
            Assert.That(root.GetProperty("endpointName").GetString(), Is.EqualTo("Sales"));
            Assert.That(root.GetProperty("servicePulseUrl").GetString(), Does.StartWith("https://servicepulse.example.com/"));
        }
    }

    [Test]
    public async Task Notifies_once_when_ServiceControl_resends_an_event()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["MessageFailed"]);
        var failedMessageId = Guid.NewGuid().ToString();
        // 100 ns precision, like ServiceControl's timestamps, whatever the resolution of this machine's clock
        var failedAt = new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond + 1_234_567, DateTimeKind.Utc);

        // ServiceControl re-sends a batch after a crash: the same event, more than once
        await scenario.Publish(MessageFailed(failedMessageId, failedAt), MessageFailed(failedMessageId, failedAt), MessageFailed(failedMessageId, failedAt));

        await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.WaitUntilIdle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await scenario.DeliveryLog(), Has.Count.EqualTo(1));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Sends_events_only_to_destinations_whose_rules_match()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var failures = scenario.Receiver.UrlFor(204, "failures");
        var heartbeats = scenario.Receiver.UrlFor(204, "heartbeats");
        var failuresId = await scenario.AddWebhook(failures, ["MessageFailed"]);
        await scenario.AddWebhook(heartbeats, ["HeartbeatStopped"]);

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.WaitUntilIdle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Single().DestinationId, Is.EqualTo(failuresId));
            Assert.That(scenario.Receiver.RequestsTo(failures), Has.Count.EqualTo(1));
            Assert.That(scenario.Receiver.RequestsTo(heartbeats), Is.Empty);
        }
    }

    [Test]
    public async Task Sends_a_resolution_to_the_destinations_of_its_failure_by_endpoint()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["MessageFailed", "MessageFailureResolvedByRetry"], endpointPattern: "Sales*");
        var failedMessageId = Guid.NewGuid().ToString();

        // The resolution carries only the failed message ID: the endpoint comes from the failure
        await scenario.Publish(MessageFailed(failedMessageId));
        await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.Publish(new MessageFailureResolvedByRetry { FailedMessageId = failedMessageId, AlternativeFailedMessageIds = [] });
        await scenario.WaitForDeliveryLog(entries => entries.Count > 1);

        var resolution = scenario.Receiver.RequestsTo(url)
            .Select(request => JsonDocument.Parse(request.Body).RootElement)
            .Single(payload => payload.GetProperty("eventType").GetString() == "MessageFailureResolvedByRetry");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolution.GetProperty("failedMessageId").GetString(), Is.EqualTo(failedMessageId));
            Assert.That(resolution.GetProperty("endpointName").GetString(), Is.EqualTo("Sales"));
            Assert.That(resolution.GetProperty("messageType").GetString(), Is.EqualTo("Sales.Messages.PlaceOrder"));
            Assert.That(resolution.GetProperty("title").GetString(), Is.EqualTo("Failed Sales.Messages.PlaceOrder in Sales was resolved by a retry"));
        }
    }

    [Test]
    public async Task Sends_the_archived_messages_of_each_endpoint_to_its_destinations()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["FailedMessagesArchived"], endpointPattern: "Sales*");
        var sales = Guid.NewGuid().ToString();
        var billing = Guid.NewGuid().ToString();

        await scenario.Publish(MessageFailed(sales), MessageFailed(billing, endpoint: "Billing"));
        await scenario.WaitUntilIdle();
        await scenario.Publish(new FailedMessagesArchived { FailedMessagesIds = [sales, billing] });
        await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.WaitUntilIdle();

        var requests = scenario.Receiver.RequestsTo(url);
        var payload = JsonDocument.Parse(requests.Single().Body).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(requests, Has.Count.EqualTo(1), "the Billing message doesn't match the Sales* rule");
            Assert.That(payload.GetProperty("endpointName").GetString(), Is.EqualTo("Sales"));
            Assert.That(payload.GetProperty("messageCount").GetInt32(), Is.EqualTo(1));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo("1 failed message from Sales archived"));
        }
    }

    [Test]
    public async Task Suppresses_deliveries_over_the_limit_and_reports_them_with_the_next_one()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        var destinationId = await scenario.AddWebhook(url, ["MessageFailed"], rateLimit: new { count = 1, window = "00:00:05", mode = "Suppress" });

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()), MessageFailed(Guid.NewGuid().ToString()), MessageFailed(Guid.NewGuid().ToString()));
        var burst = await scenario.WaitForDeliveryLog(entries => entries.Count >= 3);

        // The bucket refills one token per window
        await Task.Delay(TimeSpan.FromSeconds(5));
        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));
        await scenario.WaitForDeliveryLog(entries => entries.Count(entry => entry.Outcome == DeliveryOutcome.Delivered) >= 2);

        var payloads = scenario.Receiver.RequestsTo(url).Select(request => JsonDocument.Parse(request.Body).RootElement).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(burst.Select(entry => entry.Outcome), Is.EquivalentTo(new[] { DeliveryOutcome.Delivered, DeliveryOutcome.Suppressed, DeliveryOutcome.Suppressed }));
            Assert.That(burst.Select(entry => entry.DestinationId), Is.All.EqualTo(destinationId));
            Assert.That(payloads, Has.Count.EqualTo(2));
            Assert.That(payloads[0].TryGetProperty("suppressedCount", out _), Is.False);
            Assert.That(payloads[1].GetProperty("suppressedCount").GetInt32(), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Throttles_deliveries_over_the_limit_to_their_slots()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["MessageFailed"], rateLimit: new { count = 1, window = "00:00:02", mode = "Throttle" });

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()), MessageFailed(Guid.NewGuid().ToString()), MessageFailed(Guid.NewGuid().ToString()));
        var log = await scenario.WaitForDeliveryLog(entries => entries.Count(entry => entry.Outcome == DeliveryOutcome.Delivered) >= 3);

        var throttled = log.Where(entry => entry.Outcome == DeliveryOutcome.Throttled).OrderBy(entry => entry.ScheduledFor).ToList();
        var delivered = log.Where(entry => entry.Outcome == DeliveryOutcome.Delivered).OrderBy(entry => entry.RecordedAt).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(throttled, Has.Count.EqualTo(2));
            Assert.That(throttled[1].ScheduledFor - throttled[0].ScheduledFor, Is.EqualTo(TimeSpan.FromSeconds(2)).Within(TimeSpan.FromMilliseconds(500)), "slots are one window share apart");
            Assert.That(delivered[2].RecordedAt - delivered[0].RecordedAt, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3.5)));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(3));
        }
    }

    [Test]
    public async Task Stops_delivering_to_a_destination_once_it_is_disabled()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(204);
        var destinationId = await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));
        await scenario.WaitForDeliveryLog(entries => entries.Count > 0);

        await scenario.SetEnabled(destinationId, enabled: false);
        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));
        await scenario.WaitUntilIdle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await scenario.DeliveryLog(), Has.Count.EqualTo(1));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task Records_a_rejection_without_retrying()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(400);
        await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.WaitUntilIdle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Single().Outcome, Is.EqualTo(DeliveryOutcome.Rejected));
            Assert.That(log.Single().HttpStatus, Is.EqualTo(400));
            Assert.That(scenario.Receiver.RequestsTo(url), Has.Count.EqualTo(1));
            Assert.That(await scenario.ErrorQueueEntries(), Is.Empty);
        }
    }

    [Test]
    public async Task Retries_failing_deliveries_then_moves_them_to_the_error_queue()
    {
        scenario = await AcceptanceScenario.Start(engine);
        var url = scenario.Receiver.UrlFor(503);
        var destinationId = await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));

        // The receiver answers with Retry-After: 1, so the five delayed retries take seconds
        var log = await scenario.WaitForDeliveryLog(entries => entries.Any(entry => entry.Outcome == DeliveryOutcome.Exhausted));
        var exhausted = log.Single(entry => entry.Outcome == DeliveryOutcome.Exhausted);
        var requests = scenario.Receiver.RequestsTo(url);
        var errorQueue = await scenario.ErrorQueueEntries();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exhausted.Attempt, Is.EqualTo(6));
            Assert.That(exhausted.HttpStatus, Is.EqualTo(503));
            Assert.That(requests, Has.Count.EqualTo(6));
            Assert.That(requests.Select(request => request.Headers[DeliveryRequest.IdempotencyKeyHeader]).Distinct(), Is.EquivalentTo(new[] { exhausted.NotificationId.ToString() }));

            Assert.That(errorQueue, Has.Count.EqualTo(1));
            Assert.That(errorQueue[0].Kind, Is.EqualTo(ErrorQueueEntryKind.Delivery));
            Assert.That(errorQueue[0].DestinationId, Is.EqualTo(destinationId));
            Assert.That(errorQueue[0].NotificationId, Is.EqualTo(exhausted.NotificationId));
        }
    }

    [Test]
    public async Task Blocks_deliveries_to_internal_addresses()
    {
        scenario = await AcceptanceScenario.Start(engine, allowLoopback: false);
        var url = scenario.Receiver.UrlFor(204);
        await scenario.AddWebhook(url, ["MessageFailed"]);

        await scenario.Publish(MessageFailed(Guid.NewGuid().ToString()));

        var log = await scenario.WaitForDeliveryLog(entries => entries.Count > 0);
        await scenario.WaitUntilIdle();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.Single().Outcome, Is.EqualTo(DeliveryOutcome.Blocked));
            Assert.That(log.Single().ErrorCategory, Is.EqualTo("SsrfGuard"));
            Assert.That(scenario.Receiver.Requests, Is.Empty);
        }
    }

    internal static MessageFailed MessageFailed(string failedMessageId, DateTime? failedAt = null, string endpoint = "Sales") => new()
    {
        FailedMessageId = failedMessageId,
        MessageType = "Sales.Messages.PlaceOrder",
        NumberOfProcessingAttempts = 1,
        Status = ServiceControl.Contracts.MessageFailed.MessageStatus.Failed,
        SendingEndpoint = new ServiceControl.Contracts.MessageFailed.Endpoint { Name = "Website", Host = "web-01", HostId = Guid.NewGuid() },
        ProcessingEndpoint = new ServiceControl.Contracts.MessageFailed.Endpoint { Name = endpoint, Host = $"{endpoint.ToLowerInvariant()}-01", HostId = Guid.NewGuid() },
        FailureDetails = new ServiceControl.Contracts.MessageFailed.FailureInfo
        {
            AddressOfFailingEndpoint = "Sales@sales-01",
            TimeOfFailure = failedAt ?? DateTime.UtcNow,
            Exception = new ServiceControl.Contracts.MessageFailed.FailureInfo.ExceptionInfo
            {
                ExceptionType = "System.TimeoutException",
                Message = "The database didn't respond in time.",
            },
        },
        MessageDetails = new ServiceControl.Contracts.MessageFailed.Message
        {
            MessageId = Guid.NewGuid().ToString(),
            Headers = [],
            Body = "{}",
        },
    };
}
