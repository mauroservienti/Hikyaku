using Hikyaku.Storage.Entities;

namespace Hikyaku.Api.Rules;

sealed record RuleResponse(
    Guid Id,
    Guid DestinationId,
    bool Enabled,
    IReadOnlyList<string> EventTypes,
    string? EndpointPattern,
    string? MinimumSeverity,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static RuleResponse From(Rule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return new RuleResponse(rule.Id, rule.DestinationId, rule.Enabled, rule.EventTypes, rule.EndpointPattern, rule.MinimumSeverity, rule.CreatedAt, rule.UpdatedAt);
    }
}
