using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Storage;

/// <summary>Failed messages: their failures, resolutions and archiving.</summary>
public sealed partial class SubjectStateTracker
{
    const string MessageFailedEventType = "MessageFailed";

    /// <summary>
    /// <c>MessageFailed</c>: notify when <paramref name="timeOfFailure"/> starts a newer failure generation. Records where
    /// the message failed, for the events that follow it.
    /// </summary>
    public async Task<bool> MessageFailed(string failedMessageId, DateTimeOffset timeOfFailure, FailedMessageOrigin origin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(origin);

        timeOfFailure = ToStoredPrecision(timeOfFailure);
        var state = await Find(FailedMessageKind, failedMessageId, cancellationToken).ConfigureAwait(false);
        if (state is not null && state.Generation >= timeOfFailure)
        {
            return false;
        }

        state = Upsert(state, FailedMessageKind, failedMessageId, MessageFailedEventType, generation: timeOfFailure, lastEventAt: null);
        state.EndpointName = origin.EndpointName;
        state.MessageType = origin.MessageType;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Resolved by retry, resolved manually, edited and retried: notify when the failed message's last notified event
    /// differs from this one. These events carry only the failed message ID, so a change returns where the message
    /// failed, as recorded by its <c>MessageFailed</c>; null means the event is a duplicate.
    /// </summary>
    public async Task<FailedMessageOrigin?> FailedMessageEvent(string failedMessageId, string eventType, CancellationToken cancellationToken = default)
    {
        var state = await Find(FailedMessageKind, failedMessageId, cancellationToken).ConfigureAwait(false);
        if (state is not null && state.LastEventType == eventType)
        {
            return null;
        }

        state = Upsert(state, FailedMessageKind, failedMessageId, eventType, generation: state?.Generation, lastEventAt: null);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new FailedMessageOrigin(state.EndpointName, state.MessageType);
    }

    /// <summary>
    /// Archived and unarchived: the rule of <see cref="FailedMessageEvent"/> for every listed ID, in set-based
    /// statements. Returns how many IDs changed per endpoint the messages failed in, with a null endpoint for failures
    /// that predate Hikyaku; no groups means the event is a duplicate.
    /// </summary>
    public async Task<IReadOnlyList<FailedMessagesChange>> FailedMessagesEvent(IEnumerable<string> failedMessageIds, string eventType, CancellationToken cancellationToken = default)
    {
        var ids = failedMessageIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var existing = await db.SubjectStates
            .AsNoTracking()
            .Where(s => s.Kind == FailedMessageKind && ids.Contains(s.SubjectKey))
            .Select(s => new { s.SubjectKey, s.LastEventType, s.EndpointName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var changedStates = existing.Where(s => s.LastEventType != eventType).ToList();
        var changed = changedStates.Select(s => s.SubjectKey).ToList();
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

        return [.. changedStates
            .Select(s => s.EndpointName)
            .Concat(added.Select(_ => (string?)null))
            .GroupBy(endpoint => endpoint, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new FailedMessagesChange(group.Key, group.Count()))];
    }
}

/// <summary>
/// Where a failed message failed: the endpoint and the message type from its <c>MessageFailed</c>. Both are null when
/// the failure predates Hikyaku, or ServiceControl didn't report them.
/// </summary>
public sealed record FailedMessageOrigin(string? EndpointName, string? MessageType)
{
    public static readonly FailedMessageOrigin Unknown = new(null, null);
}

/// <summary>How many of the messages in an archive or unarchive event changed state, among those that failed in one endpoint.</summary>
public sealed record FailedMessagesChange(string? EndpointName, int Count);
