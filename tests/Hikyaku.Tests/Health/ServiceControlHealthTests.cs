using Hikyaku.Configuration;
using Hikyaku.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.Tests.Health;

public class ServiceControlHealthTests
{
    static readonly HealthSettings Health = new() { NoEventsWarningAfter = TimeSpan.FromHours(24) };

    [Test]
    public void Notes_a_quiet_period_without_degrading()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var activity = new ProcessingActivity(time);

        time.Advance(TimeSpan.FromHours(23));
        var before = HikyakuHealth(activity, time);
        time.Advance(TimeSpan.FromHours(1));
        var after = HikyakuHealth(activity, time);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(before.QuietSince, Is.Null);
            Assert.That(before.Description, Is.Null);
            Assert.That(after.Status, Is.EqualTo(HealthStatus.Healthy), "a system where nothing fails sends no events");
            Assert.That(after.QuietSince, Is.EqualTo(activity.StartedAt));
            Assert.That(after.Description, Does.Contain("EnableExternalIntegrationsPublishing"));
            Assert.That(after.LastEventAt, Is.Null);
        }
    }

    [Test]
    public void Counts_the_quiet_time_from_the_last_event()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var activity = new ProcessingActivity(time);
        time.Advance(TimeSpan.FromHours(20));
        activity.MessageReceived(typeof(MessageFailed));
        var failedAt = time.GetUtcNow();
        time.Advance(TimeSpan.FromHours(2));
        activity.MessageReceived(typeof(HeartbeatStopped));

        time.Advance(TimeSpan.FromHours(23));
        var check = HikyakuHealth(activity, time);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.QuietSince, Is.Null);
            Assert.That(check.LastEventAt, Is.EqualTo(failedAt.AddHours(2)));
            Assert.That(check.LastEvents, Is.EqualTo(new Dictionary<string, DateTimeOffset> { ["HeartbeatStopped"] = failedAt.AddHours(2), ["MessageFailed"] = failedAt }));
        }
    }

    [Test]
    public void Doesnt_count_Hikyakus_own_messages_as_events()
    {
        var time = new FakeTimeProvider();
        var activity = new ProcessingActivity(time);

        activity.MessageReceived(typeof(Hikyaku.Messaging.ForwardNotification));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(activity.LastEvents, Is.Empty);
            Assert.That(activity.LastMessageReceivedAt, Is.EqualTo(time.GetUtcNow()));
        }
    }

    static ServiceControlCheck HikyakuHealth(ProcessingActivity activity, TimeProvider time) =>
        HealthMonitor.CheckServiceControl(activity, Health, null, time.GetUtcNow());
}
