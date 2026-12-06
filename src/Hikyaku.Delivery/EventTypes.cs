using ServiceControl.Contracts;

namespace Hikyaku.Delivery;

/// <summary>The ServiceControl events Hikyaku notifies about, by name, see docs/design.md section 2.</summary>
public static class EventTypes
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(MessageFailed),
        nameof(MessageFailureResolvedByRetry),
        nameof(MessageFailureResolvedManually),
        nameof(MessageEditedAndRetried),
        nameof(FailedMessagesArchived),
        nameof(FailedMessagesUnArchived),
        nameof(HeartbeatStopped),
        nameof(HeartbeatRestored),
        nameof(CustomCheckFailed),
        nameof(CustomCheckSucceeded),
    };
}
