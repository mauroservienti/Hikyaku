using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.AuditLog;

/// <summary><c>/api/audit-log</c>, see docs/design.md sections 5.7 and 7.</summary>
static class AuditLogEndpoints
{
    public const int DefaultLimit = 100;
    public const int MaximumLimit = 500;

    public static void MapAuditLog(this RouteGroupBuilder api) =>
        api.MapGet("/audit-log", List).RequireAuthorization(ApiPolicies.Administer);

    /// <summary>The newest entries first, a page at a time.</summary>
    /// <param name="before">Only entries older than this one: the <c>next</c> value of the previous page.</param>
    /// <param name="entityId">Only the changes to this destination or rule.</param>
    static async Task<Results<Ok<AuditLogPage>, ValidationProblem>> List(long? before, int? limit, string? entityId, ApiDatabase database, CancellationToken cancellationToken)
    {
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaximumLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [$"The limit must be between 1 and {MaximumLimit}."] });
        }

        var query = database.Context.AuditLog.AsNoTracking();
        if (before is { } id)
        {
            query = query.Where(e => e.Id < id);
        }

        if (!string.IsNullOrEmpty(entityId))
        {
            query = query.Where(e => e.EntityId == entityId);
        }

        // One more than asked, to know whether there's a next page
        var entries = await query.OrderByDescending(e => e.Id).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var page = entries.Take(size).Select(AuditLogEntryResponse.From).ToArray();

        return TypedResults.Ok(new AuditLogPage(page, entries.Count > size ? page[^1].Id : null));
    }
}

/// <param name="Next">Pass as <c>before</c> to get the next page; null on the last page.</param>
sealed record AuditLogPage(AuditLogEntryResponse[] Entries, long? Next);

sealed record AuditLogEntryResponse(
    long Id,
    DateTimeOffset OccurredAt,
    string SubjectId,
    string SubjectName,
    AuditAction Action,
    string EntityType,
    string EntityId,
    IReadOnlyList<string> ChangedFields)
{
    public static AuditLogEntryResponse From(AuditLogEntry entry) =>
        new(entry.Id, entry.OccurredAt, entry.SubjectId, entry.SubjectName, entry.Action, entry.EntityType, entry.EntityId, entry.ChangedFields);
}
