using System.Text.Json;
using Hikyaku.Delivery;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Api.Rules;

/// <summary>Validates a <see cref="RuleRequest"/> and applies it to a rule.</summary>
static class RuleEditor
{
    public const int MaximumPatternLength = 400;

    /// <param name="destinationExists">Whether the requested destination exists.</param>
    /// <param name="changedFields">The changed fields, named as in the API, for the audit log.</param>
    /// <returns>Validation errors by field, or null when the request was applied.</returns>
    public static Dictionary<string, string[]>? Apply(RuleRequest request, Rule rule, bool creating, bool destinationExists, out List<string> changedFields)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(rule);

        var errors = new Dictionary<string, string[]>();
        changedFields = [];

        if (request.DestinationId is null)
        {
            errors[Field(nameof(request.DestinationId))] = ["A destination is required."];
        }
        else if (!destinationExists)
        {
            errors[Field(nameof(request.DestinationId))] = [$"There's no destination {request.DestinationId}."];
        }

        var eventTypes = (request.EventTypes ?? []).Distinct(StringComparer.Ordinal).ToList();
        var unknown = eventTypes.Where(type => !EventTypes.All.Contains(type)).ToList();
        if (eventTypes.Count == 0)
        {
            errors[Field(nameof(request.EventTypes))] = ["At least one event type is required."];
        }
        else if (unknown.Count > 0)
        {
            errors[Field(nameof(request.EventTypes))] = [$"Unknown event types: {string.Join(", ", unknown)}. Known: {string.Join(", ", EventTypes.All)}."];
        }

        var pattern = string.IsNullOrWhiteSpace(request.EndpointPattern) ? null : request.EndpointPattern.Trim();
        if (pattern?.Length > MaximumPatternLength)
        {
            errors[Field(nameof(request.EndpointPattern))] = [$"The pattern can't be longer than {MaximumPatternLength} characters."];
        }

        string? severity = null;
        if (!string.IsNullOrWhiteSpace(request.MinimumSeverity))
        {
            if (Enum.TryParse<Severity>(request.MinimumSeverity, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(request.MinimumSeverity, out _))
            {
                severity = parsed.ToString();
            }
            else
            {
                errors[Field(nameof(request.MinimumSeverity))] = [$"The minimum severity must be one of: {string.Join(", ", Enum.GetNames<Severity>())}."];
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        Set(changedFields, nameof(rule.DestinationId), creating || rule.DestinationId != request.DestinationId, () => rule.DestinationId = request.DestinationId!.Value);
        Set(changedFields, nameof(rule.Enabled), creating || rule.Enabled != request.Enabled, () => rule.Enabled = request.Enabled);
        Set(changedFields, nameof(rule.EventTypes), creating || !rule.EventTypes.SequenceEqual(eventTypes), () => rule.EventTypes = eventTypes);
        Set(changedFields, nameof(rule.EndpointPattern), creating ? pattern is not null : rule.EndpointPattern != pattern, () => rule.EndpointPattern = pattern);
        Set(changedFields, nameof(rule.MinimumSeverity), creating ? severity is not null : rule.MinimumSeverity != severity, () => rule.MinimumSeverity = severity);

        return null;
    }

    static void Set(List<string> changedFields, string field, bool changed, Action apply)
    {
        if (changed)
        {
            apply();
            changedFields.Add(Field(field));
        }
    }

    static string Field(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
