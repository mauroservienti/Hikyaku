using System.Collections.Concurrent;
using Hikyaku.Messaging;
using NServiceBus.Pipeline;

namespace Hikyaku.Health;

/// <summary>
/// When messages were last received, since startup, for the health report (docs/design.md section 7.1): any message
/// for the transport check, and ServiceControl events per type for the ServiceControl check.
/// </summary>
sealed class ProcessingActivity(TimeProvider timeProvider)
{
    readonly ConcurrentDictionary<string, DateTimeOffset> lastEvents = new(StringComparer.Ordinal);
    long lastMessageTicks;
    CriticalErrorRecord? lastCriticalError;

    /// <summary>The last critical error NServiceBus raised, such as repeated failures to receive from the transport.</summary>
    public CriticalErrorRecord? LastCriticalError => Volatile.Read(ref lastCriticalError);

    public void CriticalError(string error) => Volatile.Write(ref lastCriticalError, new CriticalErrorRecord(timeProvider.GetUtcNow(), error));

    public DateTimeOffset StartedAt { get; } = timeProvider.GetUtcNow();

    public DateTimeOffset? LastMessageReceivedAt
    {
        get
        {
            var ticks = Interlocked.Read(ref lastMessageTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>The time each ServiceControl event type was last received.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> LastEvents => new SortedDictionary<string, DateTimeOffset>(lastEvents, StringComparer.Ordinal);

    public void MessageReceived(Type messageType)
    {
        var now = timeProvider.GetUtcNow();
        Interlocked.Exchange(ref lastMessageTicks, now.UtcTicks);

        if (messageType.Namespace?.StartsWith(HikyakuEndpointConfiguration.ContractsNamespace, StringComparison.Ordinal) ?? false)
        {
            lastEvents[messageType.Name] = now;
        }
    }
}

/// <summary>Records every message received in <see cref="ProcessingActivity"/>, before its handlers run.</summary>
/// <param name="Error">NServiceBus's description, without the exception, which can name hosts and credentials.</param>
sealed record CriticalErrorRecord(DateTimeOffset At, string Error);

sealed class ProcessingActivityBehavior(ProcessingActivity activity) : Behavior<IIncomingLogicalMessageContext>
{
    public override Task Invoke(IIncomingLogicalMessageContext context, Func<Task> next)
    {
        activity.MessageReceived(context.Message.MessageType);
        return next();
    }
}
