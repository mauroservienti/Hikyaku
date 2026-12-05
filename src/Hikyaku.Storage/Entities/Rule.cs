namespace Hikyaku.Storage.Entities;

/// <summary>
/// Links a destination to a filter, see docs/design.md section 6.2.
/// </summary>
public sealed class Rule
{
    public Guid Id { get; set; }

    public Guid DestinationId { get; set; }

    public bool Enabled { get; set; }

    public List<string> EventTypes { get; set; } = [];

    /// <summary>Exact endpoint name or a glob such as <c>Sales.*</c>; null matches every endpoint.</summary>
    public string? EndpointPattern { get; set; }

    public string? MinimumSeverity { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
