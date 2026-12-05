using NUnit.Framework;

namespace Hikyaku.Delivery.Tests;

public class RuleMatcherTests
{
    static readonly Guid First = Guid.NewGuid();
    static readonly Guid Second = Guid.NewGuid();

    static readonly Notification SalesFailure = new()
    {
        EventType = "MessageFailed",
        Severity = Severity.Error,
        EndpointName = "Sales.Orders",
    };

    [Test]
    public void Matches_on_event_type()
    {
        var destinations = new[]
        {
            Destination(First, Rule("MessageFailed")),
            Destination(Second, Rule("HeartbeatStopped")),
        };

        Assert.That(RuleMatcher.Match(SalesFailure, destinations), Is.EqualTo(new[] { First }));
    }

    [Test]
    public void Delivers_once_per_destination_when_several_rules_match() =>
        Assert.That(RuleMatcher.Match(SalesFailure, [Destination(First, Rule("MessageFailed"), Rule("MessageFailed", "Sales.*"))]), Is.EqualTo(new[] { First }));

    [TestCase("Sales.Orders", true)]
    [TestCase("sales.orders", true)]
    [TestCase("Sales.*", true)]
    [TestCase("*.Orders", true)]
    [TestCase("Sales.Order?", true)]
    [TestCase("Billing.*", false)]
    [TestCase("Sales", false)]
    public void Matches_endpoint_names_and_globs(string pattern, bool expected) =>
        Assert.That(RuleMatcher.Matches(Rule("MessageFailed", pattern), SalesFailure), Is.EqualTo(expected));

    [Test]
    public void Endpoint_patterns_never_match_events_without_an_endpoint()
    {
        var archived = new Notification { EventType = "FailedMessagesArchived", Severity = Severity.Info };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(RuleMatcher.Matches(Rule("FailedMessagesArchived", "*"), archived), Is.False);
            Assert.That(RuleMatcher.Matches(Rule("FailedMessagesArchived"), archived), Is.True);
        }
    }

    [TestCase(Severity.Info, true)]
    [TestCase(Severity.Resolved, true)]
    [TestCase(Severity.Warning, true)]
    [TestCase(Severity.Error, true)]
    public void Matches_events_at_or_above_the_minimum_severity(Severity minimum, bool expected) =>
        Assert.That(RuleMatcher.Matches(Rule("MessageFailed", minimum: minimum), SalesFailure), Is.EqualTo(expected));

    [Test]
    public void Excludes_events_below_the_minimum_severity()
    {
        var restored = new Notification { EventType = "HeartbeatRestored", Severity = Severity.Resolved, EndpointName = "Sales" };

        Assert.That(RuleMatcher.Matches(Rule("HeartbeatRestored", minimum: Severity.Warning), restored), Is.False);
    }

    static DestinationRules Destination(Guid id, params RuleFilter[] rules) => new(id, rules);

    static RuleFilter Rule(string eventType, string? endpointPattern = null, Severity? minimum = null) =>
        new(new HashSet<string>([eventType], StringComparer.Ordinal), endpointPattern, minimum);
}
