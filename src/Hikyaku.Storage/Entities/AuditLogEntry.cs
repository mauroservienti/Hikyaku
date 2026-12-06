namespace Hikyaku.Storage.Entities;

/// <summary>
/// One configuration change and the user who made it, see docs/design.md section 5.7. Only field names are
/// recorded, never values, so secrets can't end up here.
/// </summary>
public sealed class AuditLogEntry
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>The user's OIDC subject ID.</summary>
    public required string SubjectId { get; set; }

    public required string SubjectName { get; set; }

    public AuditAction Action { get; set; }

    /// <summary>What was changed, e.g. <c>Destination</c>.</summary>
    public required string EntityType { get; set; }

    public required string EntityId { get; set; }

    public List<string> ChangedFields { get; set; } = [];
}

/// <remarks>Stored by name: values can be reordered or added, but not renamed.</remarks>
public enum AuditAction
{
    Created,
    Updated,
    Deleted,
    Acknowledged,
}
