namespace Hikyaku.Storage;

/// <summary>The ServiceControl instance Hikyaku checks: not answering, and answering again, see docs/design.md section 3.7.</summary>
public sealed partial class SubjectStateTracker
{
    /// <summary>
    /// The one subject of its kind: the instance at <c>ServiceControl:Url</c>. A fixed key, rather than the URL, so a
    /// changed URL ends an outage notified for the old one.
    /// </summary>
    const string ServiceControlKey = "ServiceControl.Url";

    /// <summary>
    /// Notify when the event differs from the last one notified. A recovery is never the first: with no outage
    /// notified, ServiceControl answering is how things should be. Hikyaku reports the instance's state each time it
    /// starts, so a restart during an outage doesn't notify it again.
    /// </summary>
    /// <param name="isRecovery">Whether <paramref name="eventType"/> is ServiceControl answering again.</param>
    public async Task<bool> ServiceControlEvent(string eventType, bool isRecovery, DateTimeOffset occurredAt, CancellationToken cancellationToken = default)
    {
        var state = await Find(ServiceControlKind, ServiceControlKey, cancellationToken).ConfigureAwait(false);
        if (state is null ? isRecovery : state.LastEventType == eventType)
        {
            return false;
        }

        Upsert(state, ServiceControlKind, ServiceControlKey, eventType, generation: null, lastEventAt: ToStoredPrecision(occurredAt));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
