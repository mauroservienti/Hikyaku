using Hikyaku.Configuration;
using Hikyaku.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using ServiceControl.Contracts;

namespace Hikyaku.Tests.Health;

public class TransportHealthTests
{
    const string CriticalError = "Failed to receive messages from the input queue.";

    [Test]
    public void Is_unhealthy_while_the_endpoint_isnt_running()
    {
        var time = new FakeTimeProvider();

        var check = HealthMonitor.CheckTransport(started: false, "Hikyaku", new ProcessingActivity(time), time.GetUtcNow());

        Assert.That(check.Status, Is.EqualTo(HealthStatus.Unhealthy));
    }

    [Test]
    public void Is_unhealthy_after_a_recent_critical_error()
    {
        var time = new FakeTimeProvider();
        var activity = new ProcessingActivity(time);
        activity.MessageReceived(typeof(MessageFailed));
        time.Advance(TimeSpan.FromMinutes(1));
        activity.CriticalError(CriticalError);

        time.Advance(TimeSpan.FromMinutes(9));
        var check = HealthMonitor.CheckTransport(started: true, "Hikyaku", activity, time.GetUtcNow());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Status, Is.EqualTo(HealthStatus.Unhealthy));
            Assert.That(check.Description, Does.Contain(CriticalError));
            Assert.That(check.LastCriticalError, Is.EqualTo(CriticalError));
        }
    }

    [Test]
    public void Is_degraded_when_an_older_critical_error_has_no_message_since()
    {
        var time = new FakeTimeProvider();
        var activity = new ProcessingActivity(time);
        activity.CriticalError(CriticalError);

        time.Advance(TimeSpan.FromMinutes(10));
        var check = HealthMonitor.CheckTransport(started: true, "Hikyaku", activity, time.GetUtcNow());

        Assert.That(check.Status, Is.EqualTo(HealthStatus.Degraded));
    }

    [Test]
    public void Is_healthy_once_a_message_arrives_after_the_critical_error()
    {
        var time = new FakeTimeProvider();
        var activity = new ProcessingActivity(time);
        activity.CriticalError(CriticalError);
        time.Advance(TimeSpan.FromSeconds(1));
        activity.MessageReceived(typeof(MessageFailed));

        var check = HealthMonitor.CheckTransport(started: true, "Hikyaku", activity, time.GetUtcNow());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Status, Is.EqualTo(HealthStatus.Healthy));
            Assert.That(check.LastCriticalErrorAt, Is.Not.Null, "still shown");
        }
    }

    [Test]
    public void Degrades_ServiceControl_when_it_doesnt_answer()
    {
        var time = new FakeTimeProvider();
        var url = new Uri("https://servicecontrol.example.com:33333");

        var unreachable = HealthMonitor.CheckServiceControl(new ProcessingActivity(time), new HealthSettings(), url, time.GetUtcNow(), reachable: false);
        var reachable = HealthMonitor.CheckServiceControl(new ProcessingActivity(time), new HealthSettings(), url, time.GetUtcNow(), reachable: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unreachable.Status, Is.EqualTo(HealthStatus.Degraded));
            Assert.That(unreachable.Description, Does.Contain("doesn't answer"));
            Assert.That(reachable.Status, Is.EqualTo(HealthStatus.Healthy));
            Assert.That(reachable.Reachable, Is.True);
        }
    }
}
