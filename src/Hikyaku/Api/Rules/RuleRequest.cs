namespace Hikyaku.Api.Rules;

/// <summary>The body of <c>POST</c> and <c>PUT /api/rules</c>, see docs/design.md section 6.2.</summary>
sealed record RuleRequest
{
    public Guid? DestinationId { get; init; }

    public bool Enabled { get; init; } = true;

    /// <summary>At least one event type name, e.g. <c>MessageFailed</c>.</summary>
    public List<string>? EventTypes { get; init; }

    /// <summary>Exact endpoint name or a glob such as <c>Sales.*</c>; null matches every endpoint.</summary>
    public string? EndpointPattern { get; init; }

    /// <summary>A severity name, e.g. <c>Warning</c>; null matches every severity.</summary>
    public string? MinimumSeverity { get; init; }
}
