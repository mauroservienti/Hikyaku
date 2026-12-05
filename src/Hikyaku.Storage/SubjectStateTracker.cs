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
public sealed class SubjectStateTracker(HikyakuDbContext db, TimeProvider timeProvider)
{
    public const string FailedMessageKind = "FailedMessage";
    public const string EndpointKind = "Endpoint";
    public const string CustomCheckKind = "CustomCheck";

    const string MessageFailedEventType = "MessageFailed";

    /// <summary>
    /// <c>MessageFailed</c>: notify when <paramref name="timeOfFailure"/> starts a newer failure generation.
    /// </summary>
    public async Task<bool> MessageFailed(string failedMessageId, DateTimeOffset timeOfFailure, CancellationToken cancellationToken = default)
    {
        var state = await Find(FailedMessageKind, failedMessageId, cancellationToken).ConfigureAwait(false);
        if (state is not null && state.Generation >= timeOfFailure)
        {
            return false;
        }

        Upsert(state, FailedMessageKind, failedMessageId, MessageFailedEventType, generation: timeOfFailure, lastEventAt: null);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Resolved by retry, resolved manually, edited and retried: notify when the failed message's last notified event
    /// differs from this one.
    /// </summary>
    public async Task<bool> FailedMessageEvent(string failedMessageId, string eventType, CancellationToken cancellationToken = default)
    {
        var state = await Find(FailedMessageKind, failedMessageId, cancellationToken).ConfigureAwait(false);
        if (state is not null && state.LastEventType == eventType)
        {
            return false;
        }

        Upsert(state, FailedMessageKind, failedMessageId, eventType, generation: state?.Generation, lastEventAt: null);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Archived and unarchived: the rule of <see cref="FailedMessageEvent"/> for every listed ID, in set-based
    /// statements. Returns how many IDs changed; zero means the event is a duplicate.
    /// </summary>
    public async Task<int> FailedMessagesEvent(IEnumerable<string> failedMessageIds, string eventType, CancellationToken cancellationToken = default)
    {
        var ids = failedMessageIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return 0;
        }

        var existing = await db.SubjectStates
            .AsNoTracking()
            .Where(s => s.Kind == FailedMessageKind && ids.Contains(s.SubjectKey))
            .Select(s => new { s.SubjectKey, s.LastEventType })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var changed = existing.Where(s => s.LastEventType != eventType).Select(s => s.SubjectKey).ToList();
        var known = existing.Select(s => s.SubjectKey).ToHashSet(StringComparer.Ordinal);
        var added = ids.Where(id => !known.Contains(id)).ToList();
        var now = timeProvider.GetUtcNow();

        if (changed.Count > 0)
        {
            await db.SubjectStates
                .Where(s => s.Kind == FailedMessageKind && changed.Contains(s.SubjectKey) && s.LastEventType != eventType)
                .ExecuteUpdateAsync(
                    update => update
                        .SetProperty(s => s.LastEventType, eventType)
                        .SetProperty(s => s.UpdatedAt, now)
                        .SetProperty(s => s.Version, s => s.Version + 1),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (added.Count > 0)
        {
            db.SubjectStates.AddRange(added.Select(id => new SubjectState
            {
                Kind = FailedMessageKind,
                SubjectKey = id,
                LastEventType = eventType,
                UpdatedAt = now,
                Version = 1,
            }));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return changed.Count + added.Count;
    }

    /// <summary>Heartbeat stopped and restored: notify when the event is newer than the last one for the instance.</summary>
    public Task<bool> EndpointEvent(string? endpointName, Guid? hostId, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken = default) =>
        TimestampedEvent(EndpointKind, Key(endpointName, hostId), eventType, occurredAt, cancellationToken);

    /// <summary>Custom check failed and succeeded: notify when the event is newer than the last one for the check.</summary>
    public Task<bool> CustomCheckEvent(string? customCheckId, Guid? hostId, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken = default) =>
        TimestampedEvent(CustomCheckKind, Key(customCheckId, hostId), eventType, occurredAt, cancellationToken);

    async Task<bool> TimestampedEvent(string kind, string key, string eventType, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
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

    void Upsert(SubjectState? state, string kind, string key, string eventType, DateTimeOffset? generation, DateTimeOffset? lastEventAt)
    {
        var now = timeProvider.GetUtcNow();
        if (state is null)
        {
            db.SubjectStates.Add(new SubjectState
            {
                Kind = kind,
                SubjectKey = key,
                Generation = generation,
                LastEventType = eventType,
                LastEventAt = lastEventAt,
                UpdatedAt = now,
                Version = 1,
            });
            return;
        }

        state.Generation = generation;
        state.LastEventType = eventType;
        state.LastEventAt = lastEventAt;
        state.UpdatedAt = now;
        state.Version++;
    }

    internal static string Key(string? name, Guid? hostId) => $"{name}|{hostId?.ToString("N") ?? ""}";
}
