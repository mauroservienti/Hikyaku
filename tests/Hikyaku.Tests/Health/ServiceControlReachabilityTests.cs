using Hikyaku.Configuration;
using Hikyaku.Health;
using Hikyaku.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Hikyaku.Tests.Health;

public class ServiceControlReachabilityTests
{
    static readonly Uri Url = new("https://servicecontrol.example.com:33333/");
    static readonly DateTimeOffset T0 = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    static ServiceControlReachability Create(TimeSpan unreachableAfter) => new(
        new HikyakuSettings { Health = new HealthSettings { ServiceControlUnreachableAfter = unreachableAfter } },
        new ServiceCollection().BuildServiceProvider(),
        NullLogger<ServiceControlReachability>.Instance);

    /// <summary>What the health monitor does: decide, and mark it reported once sent.</summary>
    static ServiceControlReachabilityChanged? Check(ServiceControlReachability reachability, bool answered, DateTimeOffset now)
    {
        var change = reachability.Decide(Url, answered, now);
        if (change is not null)
        {
            reachability.Reported(change);
        }

        return change;
    }

    [Test]
    public void Reports_that_ServiceControl_answers_once_after_starting()
    {
        var reachability = Create(TimeSpan.FromMinutes(5));

        var first = Check(reachability, answered: true, T0);
        var second = Check(reachability, answered: true, T0.AddSeconds(30));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first?.Reachable, Is.True, "the handler decides whether that's a recovery");
            Assert.That(first?.At, Is.EqualTo(T0));
            Assert.That(first?.ServiceControlUrl, Is.EqualTo(Url));
            Assert.That(second, Is.Null);
        }
    }

    [Test]
    public void Reports_an_outage_once_it_lasts_long_enough_with_its_start()
    {
        var reachability = Create(TimeSpan.FromMinutes(5));
        Check(reachability, answered: true, T0);

        var early = Check(reachability, answered: false, T0.AddMinutes(1));
        var late = Check(reachability, answered: false, T0.AddMinutes(6));
        var again = Check(reachability, answered: false, T0.AddMinutes(7));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(early, Is.Null);
            Assert.That(late?.Reachable, Is.False);
            Assert.That(late?.At, Is.EqualTo(T0.AddMinutes(1)), "since the first check it didn't answer");
            Assert.That(again, Is.Null);
        }
    }

    [Test]
    public void Reports_the_recovery_at_the_first_check_it_answers()
    {
        var reachability = Create(TimeSpan.FromMinutes(5));
        Check(reachability, answered: false, T0);
        Check(reachability, answered: false, T0.AddMinutes(5));

        var restored = Check(reachability, answered: true, T0.AddMinutes(6));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(restored?.Reachable, Is.True);
            Assert.That(restored?.At, Is.EqualTo(T0.AddMinutes(6)));
        }
    }

    [Test]
    public void Ignores_short_outages()
    {
        var reachability = Create(TimeSpan.FromMinutes(5));
        Check(reachability, answered: true, T0);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Check(reachability, answered: false, T0.AddMinutes(1)), Is.Null);
            Assert.That(Check(reachability, answered: true, T0.AddMinutes(2)), Is.Null);
            Assert.That(Check(reachability, answered: false, T0.AddMinutes(3)), Is.Null, "the outage counts from its own start");
            Assert.That(Check(reachability, answered: false, T0.AddMinutes(7)), Is.Null);
            Assert.That(Check(reachability, answered: false, T0.AddMinutes(8))?.At, Is.EqualTo(T0.AddMinutes(3)));
        }
    }

    [Test]
    public void Reports_at_the_first_unanswered_check_with_no_delay()
    {
        var reachability = Create(TimeSpan.Zero);

        Assert.That(Check(reachability, answered: false, T0)?.Reachable, Is.False);
    }

    [Test]
    public void Tries_again_at_the_next_check_when_a_report_could_not_be_sent()
    {
        var reachability = Create(TimeSpan.Zero);

        var unsent = reachability.Decide(Url, answered: false, T0);
        var retried = reachability.Decide(Url, answered: false, T0.AddSeconds(30));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unsent?.Reachable, Is.False);
            Assert.That(retried?.Reachable, Is.False);
            Assert.That(retried?.At, Is.EqualTo(T0), "the outage still started at the first check");
        }
    }

    [Test]
    public async Task Keeps_running_when_the_report_fails()
    {
        // No message session: sending throws, as when the endpoint can't reach the transport
        var reachability = Create(TimeSpan.Zero);

        await reachability.Observe(Url, answered: false, T0, CancellationToken.None);

        Assert.That(reachability.Decide(Url, answered: false, T0.AddSeconds(30)), Is.Not.Null, "not marked as reported");
    }
}
