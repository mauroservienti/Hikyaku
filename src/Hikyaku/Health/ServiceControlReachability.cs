using Hikyaku.Configuration;
using Hikyaku.Messaging;

namespace Hikyaku.Health;

/// <summary>
/// Turns the health monitor's checks of ServiceControl into <see cref="ServiceControlReachabilityChanged"/> messages,
/// see docs/design.md section 3.7. ServiceControl not answering is reported once it hasn't answered for
/// <see cref="HealthSettings.ServiceControlUnreachableAfter"/>, and answering again as soon as it does. Each state is
/// reported once, and again after Hikyaku restarts: the handler compares with the state it notified last.
/// </summary>
/// <remarks>
/// The message session is resolved when the first report is sent, because <c>--setup</c> creates the health monitor
/// without starting the endpoint.
/// </remarks>
sealed partial class ServiceControlReachability(HikyakuSettings settings, IServiceProvider services, ILogger<ServiceControlReachability> logger)
{
    readonly Lock gate = new();
    DateTimeOffset? unansweredSince;
    bool? reported;

    public async Task Observe(Uri serviceControlUrl, bool answered, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Decide(serviceControlUrl, answered, now) is not { } change)
        {
            return;
        }

        try
        {
            await services.GetRequiredService<IMessageSession>().SendLocal(change, cancellationToken).ConfigureAwait(false);
            Reported(change);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Not reported, so the next check tries again
            LogNotReported(logger, exception);
        }
    }

    /// <summary>The message to send after this check, if any. Not reported until <see cref="Reported"/> says so.</summary>
    internal ServiceControlReachabilityChanged? Decide(Uri serviceControlUrl, bool answered, DateTimeOffset now)
    {
        lock (gate)
        {
            if (answered)
            {
                unansweredSince = null;
                return reported == true ? null : new ServiceControlReachabilityChanged { ServiceControlUrl = serviceControlUrl, Reachable = true, At = now };
            }

            unansweredSince ??= now;
            return reported == false || now - unansweredSince < settings.Health.ServiceControlUnreachableAfter
                ? null
                : new ServiceControlReachabilityChanged { ServiceControlUrl = serviceControlUrl, Reachable = false, At = unansweredSince.Value };
        }
    }

    internal void Reported(ServiceControlReachabilityChanged change)
    {
        lock (gate)
        {
            reported = change.Reachable;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't report whether ServiceControl answers; the next health check tries again")]
    static partial void LogNotReported(ILogger logger, Exception exception);
}
