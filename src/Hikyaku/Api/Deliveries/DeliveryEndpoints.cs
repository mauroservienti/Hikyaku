using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.Deliveries;

/// <summary><c>/api/deliveries</c>: the delivery log, see docs/design.md sections 5.6 and 7.</summary>
static class DeliveryEndpoints
{
    public static void MapDeliveries(this RouteGroupBuilder api) =>
        api.MapGet("/deliveries", List).RequireAuthorization(ApiPolicies.Read);

    /// <summary>The newest deliveries first, a page at a time, see <see cref="ApiPaging"/>.</summary>
    /// <param name="destination">Only deliveries to this destination.</param>
    /// <param name="from">Only deliveries recorded at or after this time.</param>
    /// <param name="to">Only deliveries recorded before this time.</param>
    static async Task<Results<Ok<DeliveryPage>, ValidationProblem>> List(
        Guid? destination,
        DeliveryOutcome? outcome,
        string? eventType,
        DateTimeOffset? from,
        DateTimeOffset? to,
        long? before,
        int? limit,
        ApiDatabase database,
        CancellationToken cancellationToken)
    {
        if (!ApiPaging.TrySize(limit, out var size, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (from >= to)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["to"] = ["The end of the range must be after its start."] });
        }

        var query = database.Context.DeliveryLog.AsNoTracking();
        if (destination is { } destinationId)
        {
            query = query.Where(d => d.DestinationId == destinationId);
        }

        if (outcome is { } value)
        {
            query = query.Where(d => d.Outcome == value);
        }

        if (!string.IsNullOrEmpty(eventType))
        {
            query = query.Where(d => d.EventType == eventType);
        }

        if (from is { } start)
        {
            query = query.Where(d => d.RecordedAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(d => d.RecordedAt < end);
        }

        if (before is { } id)
        {
            query = query.Where(d => d.Id < id);
        }

        var entries = await query.OrderByDescending(d => d.Id).Take(size + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (page, next) = ApiPaging.Split(entries, size, d => d.Id);

        return TypedResults.Ok(new DeliveryPage([.. page.Select(DeliveryResponse.From)], next));
    }
}

/// <param name="Next">Pass as <c>before</c> to get the next page; null on the last page.</param>
sealed record DeliveryPage(DeliveryResponse[] Entries, long? Next);

/// <summary>Metadata only, as stored: no payload and no response body (section 5.6).</summary>
sealed record DeliveryResponse(
    long Id,
    DateTimeOffset RecordedAt,
    Guid NotificationId,
    Guid DestinationId,
    string EventType,
    DeliveryOutcome Outcome,
    int Attempt,
    int? HttpStatus,
    int? DurationMs,
    string? ErrorCategory,
    DateTimeOffset? ScheduledFor)
{
    public static DeliveryResponse From(DeliveryLogEntry entry) =>
        new(entry.Id, entry.RecordedAt, entry.NotificationId, entry.DestinationId, entry.EventType, entry.Outcome, entry.Attempt, entry.HttpStatus, entry.DurationMs, entry.ErrorCategory, entry.ScheduledFor);
}
