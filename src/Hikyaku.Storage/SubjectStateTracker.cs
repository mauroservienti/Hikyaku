using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Storage;

/// <summary>
/// Decides whether an event is a state change worth notifying, see docs/design.md section 3.3. ServiceControl re-sends
/// batches with new message IDs, so the outbox can't recognize them; comparing with the last notified state can.
/// Each method records the new state when it returns true. Writes go through the given context, so they commit
/// with the handler's outbox transaction. Concurrent changes to the same subject fail with a concurrency or unique-key
/// exception, and the message is retried against the committed state.
/// </summary>
/// <remarks>
/// Split by subject: this file holds what the subjects share, and each subject's rules are in
/// <c>SubjectStateTracker.{Subject}.cs</c>.
/// </remarks>
public sealed partial class SubjectStateTracker(HikyakuDbContext db, TimeProvider timeProvider)
{
    public const string FailedMessageKind = "FailedMessage";
    public const string EndpointKind = "Endpoint";
    public const string CustomCheckKind = "CustomCheck";
    public const string ServiceControlKind = "ServiceControl";

    /// <summary>The rule heartbeats and custom checks share: notify when the event is newer than the last one.</summary>
    async Task<bool> TimestampedEvent(string kind, string key, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        occurredAt = ToStoredPrecision(occurredAt);
        var state = await Find(kind, key, cancellationToken).ConfigureAwait(false);
        if (state is not null && state.LastEventAt >= occurredAt)
        {
            return false;
        }

        Upsert(state, kind, key, eventType, generation: null, lastEventAt: occurredAt);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    Task<SubjectState?> Find(string kind, string key, CancellationToken cancellationToken) =>
        db.SubjectStates.SingleOrDefaultAsync(s => s.Kind == kind && s.SubjectKey == key, cancellationToken);

    SubjectState Upsert(SubjectState? state, string kind, string key, string eventType, DateTimeOffset? generation, DateTimeOffset? lastEventAt)
    {
        var now = timeProvider.GetUtcNow();
        if (state is null)
        {
            state = new SubjectState
            {
                Kind = kind,
                SubjectKey = key,
                Generation = generation,
                LastEventType = eventType,
                LastEventAt = lastEventAt,
                UpdatedAt = now,
                Version = 1,
            };
            db.SubjectStates.Add(state);
            return state;
        }

        state.Generation = generation;
        state.LastEventType = eventType;
        state.LastEventAt = lastEventAt;
        state.UpdatedAt = now;
        state.Version++;
        return state;
    }

    /// <summary>
    /// Rounds down to whole microseconds, the precision PostgreSQL stores. ServiceControl's timestamps have 100 ns
    /// precision, so without this a re-sent event would compare as newer than the stored copy of itself.
    /// </summary>
    internal static DateTimeOffset ToStoredPrecision(DateTimeOffset value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    internal static string Key(string? name, Guid? hostId) => $"{name}|{hostId?.ToString("N") ?? ""}";
}
