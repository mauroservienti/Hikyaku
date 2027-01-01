using System.Data.Common;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;

namespace Hikyaku.Storage.Tests;

/// <summary>
/// The cases from docs/design.md section 3.3. Each call runs in its own context and transaction, like a handler.
/// </summary>
[TestFixture(DatabaseEngine.PostgreSQL)]
[TestFixture(DatabaseEngine.SQLServer)]
public class SubjectStateTrackerTests(DatabaseEngine engine)
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
    static readonly DateTimeOffset T1 = T0.AddMinutes(1);
    static readonly DateTimeOffset T2 = T0.AddMinutes(2);
    static readonly Guid HostId = Guid.NewGuid();
    static readonly FailedMessageOrigin Sales = new("Sales", "Sales.Messages.PlaceOrder");

    string schema = "";
    StorageConnectionFactory storage = null!;
    readonly FakeTimeProvider time = new(T0);

    [SetUp]
    public async Task SetUp()
    {
        schema = TestDatabases.NewSchema();
        storage = TestDatabases.Storage(engine);
        await SchemaInstaller.Install(storage, schema, commandTimeout: 30);
    }

    [TearDown]
    public async Task TearDown() => await storage.DisposeAsync();

    [Test]
    public async Task Notifies_the_first_event_for_an_unknown_subject() =>
        Assert.That(await Track(t => t.MessageFailed("f-1", T1, Sales)), Is.True);

    [Test]
    public async Task Skips_a_resent_MessageFailed()
    {
        await Track(t => t.MessageFailed("f-1", T1, Sales));

        Assert.That(await Track(t => t.MessageFailed("f-1", T1, Sales)), Is.False);
    }

    // ServiceControl's timestamps have 100 ns precision; PostgreSQL stores microseconds, and both engines must agree
    [Test]
    public async Task Skips_a_resent_MessageFailed_with_a_sub_microsecond_timestamp()
    {
        var failedAt = T1.AddTicks(7);
        await Track(t => t.MessageFailed("f-1", failedAt, Sales));

        Assert.That(await Track(t => t.MessageFailed("f-1", failedAt, Sales)), Is.False);
    }

    [Test]
    public async Task Skips_a_resent_heartbeat_event_with_a_sub_microsecond_timestamp()
    {
        var detectedAt = T1.AddTicks(7);
        await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatStopped", detectedAt));

        Assert.That(await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatStopped", detectedAt)), Is.False);
    }

    [Test]
    public async Task Treats_failures_within_the_same_microsecond_as_one()
    {
        await Track(t => t.MessageFailed("f-1", T1.AddTicks(1), Sales));

        // Both round down to T1: the same failure as far as the stored state can tell
        Assert.That(await Track(t => t.MessageFailed("f-1", T1.AddTicks(9), Sales)), Is.False);
    }

    [Test]
    public async Task Notifies_a_resent_MessageFailed_that_shows_a_newer_failure()
    {
        await Track(t => t.MessageFailed("f-1", T1, Sales));

        Assert.That(await Track(t => t.MessageFailed("f-1", T2, Sales)), Is.True);
    }

    [Test]
    public async Task Notifies_every_resolve_when_a_message_fails_again_in_between()
    {
        var results = new[]
        {
            await Track(t => t.MessageFailed("f-1", T1, Sales)),
            await IsLifecycleChange("f-1", "MessageFailureResolvedByRetry"),
            await Track(t => t.MessageFailed("f-1", T2, Sales)),
            await IsLifecycleChange("f-1", "MessageFailureResolvedByRetry"),
        };

        Assert.That(results, Is.All.True);
    }

    [Test]
    public async Task Skips_a_resent_resolve()
    {
        await Track(t => t.MessageFailed("f-1", T1, Sales));
        await IsLifecycleChange("f-1", "MessageFailureResolvedManually");

        Assert.That(await IsLifecycleChange("f-1", "MessageFailureResolvedManually"), Is.False);
    }

    [Test]
    public async Task Skips_a_stale_MessageFailed_after_the_failure_was_resolved()
    {
        await Track(t => t.MessageFailed("f-1", T2, Sales));
        await IsLifecycleChange("f-1", "MessageFailureResolvedByRetry");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Track(t => t.MessageFailed("f-1", T1, Sales)), Is.False);
            Assert.That(await Track(t => t.MessageFailed("f-1", T2, Sales)), Is.False);
        }
    }

    [Test]
    public async Task Returns_where_the_message_failed_with_a_lifecycle_change()
    {
        await Track(t => t.MessageFailed("f-1", T1, Sales));

        var origin = await Track(t => t.FailedMessageEvent("f-1", "MessageFailureResolvedByRetry"));

        Assert.That(origin, Is.EqualTo(Sales));
    }

    [Test]
    public async Task Returns_an_unknown_origin_for_a_failure_that_predates_Hikyaku()
    {
        var origin = await Track(t => t.FailedMessageEvent("f-1", "MessageFailureResolvedManually"));

        Assert.That(origin, Is.EqualTo(FailedMessageOrigin.Unknown));
    }

    [Test]
    public async Task Keeps_the_origin_through_archiving_and_takes_it_from_the_latest_failure()
    {
        var moved = new FailedMessageOrigin("Sales.V2", "Sales.Messages.PlaceOrder");
        await Track(t => t.MessageFailed("f-1", T1, Sales));
        await CountChanged(["f-1"], "FailedMessagesArchived");
        await CountChanged(["f-1"], "FailedMessagesUnArchived");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Track(t => t.FailedMessageEvent("f-1", "MessageFailureResolvedManually")), Is.EqualTo(Sales));

            await Track(t => t.MessageFailed("f-1", T2, moved));
            Assert.That(await Track(t => t.FailedMessageEvent("f-1", "MessageFailureResolvedManually")), Is.EqualTo(moved));
        }
    }

    [Test]
    public async Task Counts_the_archived_messages_that_changed()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountChanged(["a", "b", "b"], "FailedMessagesArchived"), Is.EqualTo(2));
            Assert.That(await CountChanged(["a", "b"], "FailedMessagesArchived"), Is.Zero);
            Assert.That(await CountChanged(["a"], "FailedMessagesUnArchived"), Is.EqualTo(1));
            Assert.That(await CountChanged(["a", "b", "c"], "FailedMessagesArchived"), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Groups_the_archived_messages_that_changed_by_the_endpoint_they_failed_in()
    {
        var billing = new FailedMessageOrigin("Billing", "Billing.Messages.ChargeCard");
        await Track(t => t.MessageFailed("s-1", T1, Sales));
        await Track(t => t.MessageFailed("s-2", T1, Sales));
        await Track(t => t.MessageFailed("b-1", T1, billing));
        await CountChanged(["s-2"], "FailedMessagesArchived");

        var changes = await Track(t => t.FailedMessagesEvent(["s-1", "s-2", "b-1", "unknown"], "FailedMessagesArchived"));

        Assert.That(changes, Is.EqualTo(new[]
        {
            new FailedMessagesChange(null, 1),
            new FailedMessagesChange("Billing", 1),
            new FailedMessagesChange("Sales", 1),
        }));
    }

    [Test]
    public async Task Handles_bulk_archives_with_thousands_of_ids()
    {
        var ids = Enumerable.Range(0, 5000).Select(i => $"bulk-{i}").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await CountChanged(ids, "FailedMessagesArchived"), Is.EqualTo(5000));
            Assert.That(await CountChanged(ids, "FailedMessagesUnArchived"), Is.EqualTo(5000));
            Assert.That(await CountChanged(ids, "FailedMessagesUnArchived"), Is.Zero);
        }
    }

    [Test]
    public async Task Notifies_heartbeat_changes_and_skips_duplicates_and_stale_events()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatStopped", T1)), Is.True);
            Assert.That(await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatStopped", T1)), Is.False);
            Assert.That(await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatRestored", T2)), Is.True);
            Assert.That(await Track(t => t.EndpointEvent("Sales", HostId, "HeartbeatStopped", T0)), Is.False);
            Assert.That(await Track(t => t.EndpointEvent("Sales", Guid.NewGuid(), "HeartbeatStopped", T1)), Is.True, "another instance is another subject");
        }
    }

    [Test]
    public async Task Notifies_custom_check_changes_and_skips_duplicates()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Track(t => t.CustomCheckEvent("Gateway", HostId, "CustomCheckFailed", T1)), Is.True);
            Assert.That(await Track(t => t.CustomCheckEvent("Gateway", HostId, "CustomCheckFailed", T1)), Is.False);
            Assert.That(await Track(t => t.CustomCheckEvent("Gateway", HostId, "CustomCheckSucceeded", T2)), Is.True);
        }
    }

    [Test]
    public async Task Notifies_ServiceControl_outages_once_and_recoveries_only_after_an_outage()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlRestored", isRecovery: true, T0)), Is.False, "answering is the normal state");
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlUnreachable", isRecovery: false, T1)), Is.True);
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlUnreachable", isRecovery: false, T2)), Is.False, "reported again after a restart");
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlRestored", isRecovery: true, T2)), Is.True);
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlRestored", isRecovery: true, T2)), Is.False);
            Assert.That(await Track(t => t.ServiceControlEvent("ServiceControlUnreachable", isRecovery: false, T2.AddMinutes(1))), Is.True, "a new outage");
        }
    }

    [Test]
    public async Task Rolls_back_with_the_handler_transaction()
    {
        await using (var connection = await Open())
        await using (var transaction = await connection.BeginTransactionAsync())
        await using (var db = HikyakuDbContext.Create(engine, schema, connection, transaction))
        {
            await new SubjectStateTracker(db, time).MessageFailed("f-1", T1, Sales);
            await transaction.RollbackAsync();
        }

        Assert.That(await Track(t => t.MessageFailed("f-1", T1, Sales)), Is.True);
    }

    async Task<int> CountChanged(IEnumerable<string> failedMessageIds, string eventType) =>
        (await Track(t => t.FailedMessagesEvent(failedMessageIds, eventType))).Sum(change => change.Count);

    async Task<bool> IsLifecycleChange(string failedMessageId, string eventType) =>
        await Track(t => t.FailedMessageEvent(failedMessageId, eventType)) is not null;

    async Task<T> Track<T>(Func<SubjectStateTracker, Task<T>> action)
    {
        await using var connection = await Open();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var db = HikyakuDbContext.Create(engine, schema, connection, transaction);

        var result = await action(new SubjectStateTracker(db, time));

        await transaction.CommitAsync();
        return result;
    }

    async Task<DbConnection> Open()
    {
        var connection = storage.CreateConnection();
        await connection.OpenAsync();
        return connection;
    }
}
