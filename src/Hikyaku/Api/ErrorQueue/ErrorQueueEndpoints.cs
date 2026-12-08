using System.Security.Claims;
using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.ErrorQueue;

/// <summary>
/// <c>/api/error-queue</c>: the messages recorded when they were moved to Hikyaku's error queue, see docs/design.md
/// section 3.6. Acknowledging an entry only hides it; the message stays in the queue.
/// </summary>
static class ErrorQueueEndpoints
{
    public static void MapErrorQueue(this RouteGroupBuilder api)
    {
        var errorQueue = api.MapGroup("/error-queue");

        errorQueue.MapGet("/", List).RequireAuthorization(ApiPolicies.Read);
        errorQueue.MapPost("/{id:long}/acknowledge", Acknowledge).RequireAuthorization(ApiPolicies.Write);
    }

    /// <summary>The newest entries first, a page at a time, see <see cref="ApiPaging"/>.</summary>
    /// <param name="acknowledged">False, the default, for the entries still to deal with; true for the acknowledged ones.</param>
    static async Task<Results<Ok<ErrorQueuePage>, ValidationProblem>> List(
        bool? acknowledged,
        ErrorQueueEntryKind? kind,
        long? before,
        int? limit,
        ApiDatabase database,
        CancellationToken cancellationToken)
    {
        if (!ApiPaging.TrySize(limit, out var size, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        var query = database.Context.ErrorQueueEntries.AsNoTracking();
        query = acknowledged == true ? query.Where(e => e.AcknowledgedAt != null) : query.Where(e => e.AcknowledgedAt == null);

        if (kind is { } value)
        {
            query = query.Where(e => e.Kind == value);
        }

        if (before is { } id)
        {
            query = query.Where(e => e.Id < id);
        }

        var entries = await query.OrderByDescending(e => e.Id).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (page, next) = ApiPaging.Split(entries, size, e => e.Id);

        return TypedResults.Ok(new ErrorQueuePage([.. page.Select(ErrorQueueEntryResponse.From)], next));
    }

    /// <summary>
    /// Marks the entry as dealt with, and audits that. Acknowledging an entry again keeps the first acknowledgement
    /// and records nothing, even when two users acknowledge it at the same time.
    /// </summary>
    static async Task<Results<Ok<ErrorQueueEntryResponse>, NotFound>> Acknowledge(
        long id,
        ClaimsPrincipal user,
        ApiDatabase database,
        AuditTrail audit,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var context = database.Context;
        var subjectId = user.FindFirst(ApiClaims.SubjectId)?.Value ?? "unknown";
        var now = timeProvider.GetUtcNow();

        await using (var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            // Only the first acknowledgement changes the row, so only it is audited
            var acknowledged = await context.ErrorQueueEntries
                .Where(e => e.Id == id && e.AcknowledgedAt == null)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(e => e.AcknowledgedAt, now).SetProperty(e => e.AcknowledgedBy, subjectId),
                    cancellationToken)
                .ConfigureAwait(false);

            if (acknowledged == 1)
            {
                audit.Add(user, AuditAction.Acknowledged, nameof(ErrorQueueEntry), id.ToString(System.Globalization.CultureInfo.InvariantCulture), []);
                await audit.SaveChanges(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var entry = await context.ErrorQueueEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken).ConfigureAwait(false);
        return entry is null ? TypedResults.NotFound() : TypedResults.Ok(ErrorQueueEntryResponse.From(entry));
    }
}

/// <param name="Next">Pass as <c>before</c> to get the next page; null on the last page.</param>
sealed record ErrorQueuePage(ErrorQueueEntryResponse[] Entries, long? Next);

/// <param name="ExceptionMessage">Redacted when it was recorded (section 5.4).</param>
/// <param name="AcknowledgedBy">The subject ID of the user who acknowledged the entry.</param>
sealed record ErrorQueueEntryResponse(
    long Id,
    string MessageId,
    ErrorQueueEntryKind Kind,
    string? MessageType,
    DateTimeOffset MovedAt,
    Guid? DestinationId,
    Guid? NotificationId,
    string? EventType,
    string? Subject,
    string? ExceptionType,
    string? ExceptionMessage,
    DateTimeOffset? AcknowledgedAt,
    string? AcknowledgedBy)
{
    public static ErrorQueueEntryResponse From(ErrorQueueEntry entry) =>
        new(entry.Id, entry.MessageId, entry.Kind, entry.MessageType, entry.MovedAt, entry.DestinationId, entry.NotificationId, entry.EventType, entry.Subject, entry.ExceptionType, entry.ExceptionMessage, entry.AcknowledgedAt, entry.AcknowledgedBy);
}
