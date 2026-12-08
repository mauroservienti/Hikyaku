using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.AuditLog;

/// <summary><c>/api/audit-log</c>, see docs/design.md sections 5.7 and 7.</summary>
static class AuditLogEndpoints
{
    public static void MapAuditLog(this RouteGroupBuilder api) =>
        api.MapGet("/audit-log", List).RequireAuthorization(ApiPolicies.Administer);

    /// <summary>The newest entries first, a page at a time.</summary>
    /// <param name="before">Only entries older than this one: the <c>next</c> value of the previous page.</param>
    /// <param name="entityId">Only the changes to this destination or rule.</param>
    /// <param name="from">Only entries recorded at or after this time.</param>
    /// <param name="to">Only entries recorded before this time.</param>
    static async Task<Results<Ok<AuditLogPage>, ValidationProblem>> List(long? before, int? limit, string? entityId, DateTimeOffset? from, DateTimeOffset? to, ApiDatabase database, CancellationToken cancellationToken)
    {
        if (!ApiPaging.TrySize(limit, out var size, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (from >= to)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["to"] = ["The end of the range must be after its start."] });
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

        if (from is { } start)
        {
            query = query.Where(e => e.OccurredAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(e => e.OccurredAt < end);
        }

        var entries = await query.OrderByDescending(e => e.Id).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (page, next) = ApiPaging.Split(entries, size, e => e.Id);

        return TypedResults.Ok(new AuditLogPage([.. page.Select(AuditLogEntryResponse.From)], next));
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
