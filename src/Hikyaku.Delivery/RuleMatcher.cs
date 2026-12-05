using System.Text.RegularExpressions;

namespace Hikyaku.Delivery;

/// <summary>A destination's enabled rules, as the fan-out sees them.</summary>
public sealed record DestinationRules(Guid DestinationId, IReadOnlyList<RuleFilter> Rules);

/// <param name="EventTypes">Event type names, e.g. <c>MessageFailed</c>.</param>
/// <param name="EndpointPattern">Exact endpoint name or a glob with <c>*</c> and <c>?</c>; null matches every event.</param>
/// <param name="MinimumSeverity">Null matches every severity.</param>
public sealed record RuleFilter(IReadOnlySet<string> EventTypes, string? EndpointPattern, Severity? MinimumSeverity);

/// <summary>
/// Picks the destinations a notification goes to, see docs/design.md section 6.2: each destination with at least one
/// matching rule, once, even when several rules match.
/// </summary>
public static class RuleMatcher
{
    public static IReadOnlyList<Guid> Match(Notification notification, IEnumerable<DestinationRules> destinations)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(destinations);

        return [.. destinations
            .Where(destination => destination.Rules.Any(rule => Matches(rule, notification)))
            .Select(destination => destination.DestinationId)
            .Distinct()];
    }

    /// <remarks>
    /// Severities are ordered Info, Resolved, Warning, Error. A rule with a minimum of Warning gets warnings and
    /// errors, not resolutions. An endpoint pattern never matches events without an endpoint, such as archive events.
    /// </remarks>
    internal static bool Matches(RuleFilter rule, Notification notification)
    {
        if (!rule.EventTypes.Contains(notification.EventType))
        {
            return false;
        }

        if (rule.MinimumSeverity is { } minimum && notification.Severity < minimum)
        {
            return false;
        }

        return rule.EndpointPattern is null || (notification.EndpointName is { } endpoint && GlobMatches(rule.EndpointPattern, endpoint));
    }

    static bool GlobMatches(string pattern, string value)
    {
        if (!pattern.Contains('*', StringComparison.Ordinal) && !pattern.Contains('?', StringComparison.Ordinal))
        {
            return string.Equals(pattern, value, StringComparison.OrdinalIgnoreCase);
        }

        var regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}
