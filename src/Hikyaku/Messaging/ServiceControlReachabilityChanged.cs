namespace Hikyaku.Messaging;

/// <summary>
/// The health monitor's view of ServiceControl changed, see docs/design.md section 3.7. Sent locally, so the
/// notification goes out through the same rules, outbox and duplicate check as ServiceControl's own events.
/// </summary>
public sealed class ServiceControlReachabilityChanged : ICommand
{
    public required Uri ServiceControlUrl { get; set; }

    public bool Reachable { get; set; }

    /// <summary>When ServiceControl stopped answering, or the first check it answered again.</summary>
    public DateTimeOffset At { get; set; }
}
