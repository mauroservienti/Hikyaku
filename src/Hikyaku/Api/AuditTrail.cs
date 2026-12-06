using System.Security.Claims;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Api;

/// <summary>
/// Records configuration changes with the user who made them, see docs/design.md section 5.7. Entries are saved with
/// the change itself, and written to the <c>Hikyaku.Audit</c> log category once it's committed.
/// </summary>
sealed partial class AuditTrail(ApiDatabase database, TimeProvider timeProvider, ILoggerFactory loggerFactory)
{
    public const string LogCategory = "Hikyaku.Audit";

    readonly ILogger logger = loggerFactory.CreateLogger(LogCategory);
    readonly List<AuditLogEntry> pending = [];

    /// <param name="changedFields">Field names only: values, and above all secrets, are never recorded.</param>
    public void Add(ClaimsPrincipal user, AuditAction action, string entityType, string entityId, IEnumerable<string> changedFields)
    {
        ArgumentNullException.ThrowIfNull(user);

        var entry = new AuditLogEntry
        {
            OccurredAt = timeProvider.GetUtcNow(),
            SubjectId = user.FindFirst(ApiClaims.SubjectId)?.Value ?? "unknown",
            SubjectName = user.FindFirst(ApiClaims.SubjectName)?.Value ?? "unknown",
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            ChangedFields = [.. changedFields],
        };
        database.Context.AuditLog.Add(entry);
        pending.Add(entry);
    }

    /// <summary>Saves the change and its audit entries together, then logs the entries.</summary>
    public async Task SaveChanges(CancellationToken cancellationToken)
    {
        await database.Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var entry in pending)
        {
            LogChange(logger, entry.SubjectId, entry.SubjectName, entry.Action, entry.EntityType, entry.EntityId, entry.ChangedFields);
        }

        pending.Clear();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{SubjectName} ({SubjectId}) {Action} {EntityType} {EntityId}, fields: {ChangedFields}")]
    static partial void LogChange(ILogger logger, string subjectId, string subjectName, AuditAction action, string entityType, string entityId, List<string> changedFields);
}
