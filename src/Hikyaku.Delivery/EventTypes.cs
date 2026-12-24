using ServiceControl.Contracts;

namespace Hikyaku.Delivery;

/// <summary>The events Hikyaku notifies about, by name, see docs/design.md section 2.</summary>
public static class EventTypes
{
    /// <summary>Hikyaku's own event: ServiceControl hasn't answered for <c>Health:ServiceControlUnreachableAfter</c>.</summary>
    public const string ServiceControlUnreachable = nameof(ServiceControlUnreachable);

    /// <summary>Hikyaku's own event: ServiceControl answers again after <see cref="ServiceControlUnreachable"/>.</summary>
    public const string ServiceControlRestored = nameof(ServiceControlRestored);

    /// <summary>The events ServiceControl publishes and Hikyaku subscribes to.</summary>
    public static readonly IReadOnlySet<string> ServiceControl = new HashSet<string>(StringComparer.Ordinal)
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

    /// <summary>Every event a rule can select: ServiceControl's, and Hikyaku's own.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>([.. ServiceControl, ServiceControlUnreachable, ServiceControlRestored], StringComparer.Ordinal);
}
