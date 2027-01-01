using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Hikyaku.Configuration;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Hikyaku.Health;

/// <summary>
/// Runs the checks of docs/design.md section 7.1 every <see cref="Interval"/> and keeps the last report, so reading
/// the report doesn't load the database. A check that fails is reported as unhealthy, and the others still run.
/// </summary>
sealed partial class HealthMonitor(
    HikyakuSettings settings,
    StorageConnectionFactory storage,
    ProcessingActivity activity,
    IHostApplicationLifetime lifetime,
    IDataProtectionProvider dataProtection,
    IKeyManager keyManager,
    TimeProvider timeProvider,
    IHttpClientFactory httpClients,
    ServiceControlReachability reachability,
    ILogger<HealthMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>The client that checks ServiceControl answers, with its own short timeout.</summary>
    public const string ServiceControlClient = "Hikyaku.Health.ServiceControl";

    public static readonly TimeSpan ServiceControlTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long a critical error makes the transport unhealthy, when no message arrived since.</summary>
    public static readonly TimeSpan CriticalErrorWindow = TimeSpan.FromMinutes(10);

    static readonly DeliveryOutcome[] Failures = [DeliveryOutcome.Rejected, DeliveryOutcome.Blocked, DeliveryOutcome.Exhausted];

    static readonly string Version =
        typeof(HealthMonitor).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    readonly SemaphoreSlim gate = new(1, 1);
    HealthReport? latest;

    /// <summary>The last report, or a new one when none was made yet.</summary>
    public async Task<HealthReport> Current(CancellationToken cancellationToken) =>
        Volatile.Read(ref latest) ?? await Check(cancellationToken).ConfigureAwait(false);

    public async Task<HealthReport> Check(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await Run(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref latest, report);
            return report;
        }
        finally
        {
            gate.Release();
        }
    }

    public override void Dispose()
    {
        gate.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The endpoint starts after this service, so the first check waits for it
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        {
            await started.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
        }

        using var timer = new PeriodicTimer(Interval, timeProvider);
        do
        {
            try
            {
                await Check(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    async Task<HealthReport> Run(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var instance = new InstanceInfo(Version, activity.StartedAt, settings.EndpointName, settings.TransportType, settings.StorageType?.ToString() ?? "");

        var transport = CheckTransport(lifetime.ApplicationStarted.IsCancellationRequested, settings.EndpointName, activity, now);
        var reachable = PingServiceControl(cancellationToken);
        var database = await CheckDatabase(cancellationToken).ConfigureAwait(false);
        var answered = await reachable.ConfigureAwait(false);
        if (answered is { } answer && settings.ServiceControl.Url is { } url)
        {
            await reachability.Observe(url, answer, now, cancellationToken).ConfigureAwait(false);
        }

        var serviceControl = CheckServiceControl(activity, settings.Health, settings.ServiceControl.Url, now, answered);
        var deliveries = await Guard(() => CheckDeliveries(now, cancellationToken), status => new DeliveriesCheck(status, "The deliveries couldn't be read from the database.", settings.Health.ConsecutiveFailuresWarning, [])).ConfigureAwait(false);
        var errorQueue = await Guard(() => CheckErrorQueue(cancellationToken), status => new ErrorQueueCheck(status, "The error-queue entries couldn't be read from the database.", 0)).ConfigureAwait(false);
        var secrets = CheckSecrets(now);

        HealthStatus[] statuses = [transport.Status, database.Status, serviceControl.Status, deliveries.Status, errorQueue.Status, secrets.Status];
        return new HealthReport(statuses.Min(), now, instance, transport, database, serviceControl, deliveries, errorQueue, secrets);
    }

    /// <summary>
    /// The transport is unhealthy while the endpoint isn't running, or when NServiceBus raised a critical error in the
    /// last <see cref="CriticalErrorWindow"/> and no message arrived since: transports raise one when they keep failing
    /// to receive, as when the broker goes away. An older critical error with no message since only degrades it, as
    /// the transport may have recovered with nothing to receive.
    /// </summary>
    internal static TransportCheck CheckTransport(bool started, string inputQueue, ProcessingActivity activity, DateTimeOffset now)
    {
        var lastMessage = activity.LastMessageReceivedAt;
        var critical = activity.LastCriticalError;
        var unresolved = critical is not null && (lastMessage is null || lastMessage < critical.At);

        var (status, description) = (started, unresolved) switch
        {
            (false, _) => (HealthStatus.Unhealthy, "The endpoint isn't running."),
            (true, true) when now - critical!.At < CriticalErrorWindow => (HealthStatus.Unhealthy, $"The transport reported a critical error at {critical.At:u}: {critical.Error} Check that the broker or database is reachable."),
            (true, true) => (HealthStatus.Degraded, $"No message was received since the transport reported a critical error at {critical!.At:u}: {critical.Error}"),
            _ => (HealthStatus.Healthy, (string?)null),
        };

        return new TransportCheck(status, description, started, inputQueue, lastMessage, critical?.At, critical?.Error);
    }

    /// <summary>
    /// Whether ServiceControl answers at all: any HTTP response counts, since its API needs a token. Null when
    /// <c>ServiceControl.Url</c> isn't set.
    /// </summary>
    async Task<bool?> PingServiceControl(CancellationToken cancellationToken)
    {
        if (settings.ServiceControl.Url is not { } url)
        {
            return null;
        }

        try
        {
            var client = httpClients.CreateClient(ServiceControlClient);
            using var response = await client.GetAsync(new Uri(WithTrailingSlash(url), IdentityProviderPath), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, "ServiceControl", exception);
            return false;
        }
    }

    const string IdentityProviderPath = Api.IdentityProvider.ServiceControlPath;

    static Uri WithTrailingSlash(Uri url) => url.AbsoluteUri.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");

    async Task<DatabaseCheck> CheckDatabase(CancellationToken cancellationToken)
    {
        try
        {
            var start = Stopwatch.GetTimestamp();
            await using (var connection = storage.CreateConnection())
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT 1";
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            var roundTrip = (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var pending = await SchemaInstaller.Pending(storage, settings.Database.Schema, settings.Database.CommandTimeout, cancellationToken).ConfigureAwait(false);

            return pending.Count == 0
                ? new DatabaseCheck(HealthStatus.Healthy, null, true, roundTrip, pending)
                : new DatabaseCheck(HealthStatus.Unhealthy, "Schema scripts are pending: run Hikyaku with --setup.", true, roundTrip, pending);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, "database", exception);
            return new DatabaseCheck(HealthStatus.Unhealthy, "The database isn't reachable.", false, null, []);
        }
    }

    /// <summary>
    /// Degraded when ServiceControl doesn't answer; Hikyaku keeps delivering while its API is down, since events come
    /// through the transport. No event for a while is only a notice, <see cref="ServiceControlCheck.QuietSince"/>: it
    /// may be a configuration problem, or a system where nothing failed.
    /// </summary>
    internal static ServiceControlCheck CheckServiceControl(ProcessingActivity activity, HealthSettings health, Uri? url, DateTimeOffset now, bool? reachable = null)
    {
        var lastEvents = activity.LastEvents;
        DateTimeOffset? lastEventAt = lastEvents.Count == 0 ? null : lastEvents.Values.Max();
        var warnAfter = health.NoEventsWarningAfter;

        // Before the first event, the time without events counts from startup
        var quietSince = lastEventAt ?? activity.StartedAt;
        var quiet = now - quietSince >= warnAfter;

        string[] descriptions =
        [
            .. reachable == false ? [$"ServiceControl doesn't answer at {url}."] : Array.Empty<string>(),
            .. quiet ? [$"No event from ServiceControl since {quietSince:u}. That's expected if nothing failed and no endpoint or custom check changed. If you expected events, check that ServiceControl has EnableExternalIntegrationsPublishing set to true, and that Hikyaku subscribes on the same transport."] : Array.Empty<string>(),
        ];

        return new ServiceControlCheck(
            reachable == false ? HealthStatus.Degraded : HealthStatus.Healthy,
            descriptions.Length > 0 ? string.Join(" ", descriptions) : null,
            url,
            lastEventAt,
            lastEvents,
            warnAfter,
            reachable,
            quiet ? quietSince : null);
    }

    async Task<DeliveriesCheck> CheckDeliveries(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = storage.CreateConnection();
        await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);

        var destinations = await db.Destinations.AsNoTracking().OrderBy(d => d.Name).Select(d => new { d.Id, d.Name, d.Enabled }).ToListAsync(cancellationToken).ConfigureAwait(false);

        var lastSuccess = await db.DeliveryLog.Where(d => d.Outcome == DeliveryOutcome.Delivered)
            .GroupBy(d => d.DestinationId).Select(g => new { DestinationId = g.Key, At = g.Max(d => d.RecordedAt) })
            .ToDictionaryAsync(x => x.DestinationId, x => x.At, cancellationToken).ConfigureAwait(false);
        var lastFailure = await db.DeliveryLog.Where(d => Failures.Contains(d.Outcome))
            .GroupBy(d => d.DestinationId).Select(g => new { DestinationId = g.Key, At = g.Max(d => d.RecordedAt) })
            .ToDictionaryAsync(x => x.DestinationId, x => x.At, cancellationToken).ConfigureAwait(false);

        var dayAgo = now.AddHours(-24);
        var hourAgo = now.AddHours(-1);
        var lastDay = await CountByOutcome(db.DeliveryLog.Where(d => d.RecordedAt >= dayAgo), cancellationToken).ConfigureAwait(false);
        var lastHour = await CountByOutcome(db.DeliveryLog.Where(d => d.RecordedAt >= hourAgo), cancellationToken).ConfigureAwait(false);
        var waiting = await db.DeliveryLog.Where(d => d.Outcome == DeliveryOutcome.Throttled && d.ScheduledFor > now)
            .GroupBy(d => d.DestinationId).Select(g => new { DestinationId = g.Key, Count = g.Count(), Until = g.Max(d => d.ScheduledFor) })
            .ToDictionaryAsync(x => x.DestinationId, cancellationToken).ConfigureAwait(false);

        var result = new List<DestinationDeliveries>(destinations.Count);
        foreach (var destination in destinations)
        {
            var success = lastSuccess.TryGetValue(destination.Id, out var s) ? s : (DateTimeOffset?)null;
            var failure = lastFailure.TryGetValue(destination.Id, out var f) ? f : (DateTimeOffset?)null;

            var consecutive = 0;
            if (failure > success || (failure is not null && success is null))
            {
                var since = success ?? DateTimeOffset.MinValue;
                consecutive = await db.DeliveryLog.CountAsync(d => d.DestinationId == destination.Id && Failures.Contains(d.Outcome) && d.RecordedAt > since, cancellationToken).ConfigureAwait(false);
            }

            result.Add(new DestinationDeliveries(
                destination.Id,
                destination.Name,
                destination.Enabled,
                success,
                failure,
                consecutive,
                lastHour.GetValueOrDefault(destination.Id) ?? new Dictionary<DeliveryOutcome, int>(),
                lastDay.GetValueOrDefault(destination.Id) ?? new Dictionary<DeliveryOutcome, int>(),
                waiting.TryGetValue(destination.Id, out var w) ? w.Count : 0,
                w?.Until));
        }

        var warning = settings.Health.ConsecutiveFailuresWarning;
        var failing = result.Where(d => d.ConsecutiveFailures >= warning).Select(d => d.Name).ToList();

        return new DeliveriesCheck(
            failing.Count == 0 ? HealthStatus.Healthy : HealthStatus.Degraded,
            failing.Count == 0 ? null : $"{warning} or more deliveries in a row failed to: {string.Join(", ", failing)}.",
            warning,
            result);
    }

    static async Task<Dictionary<Guid, Dictionary<DeliveryOutcome, int>>> CountByOutcome(IQueryable<DeliveryLogEntry> deliveries, CancellationToken cancellationToken)
    {
        var counts = await deliveries
            .GroupBy(d => new { d.DestinationId, d.Outcome })
            .Select(g => new { g.Key.DestinationId, g.Key.Outcome, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return counts.GroupBy(c => c.DestinationId).ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Outcome, c => c.Count));
    }

    async Task<ErrorQueueCheck> CheckErrorQueue(CancellationToken cancellationToken)
    {
        await using var connection = storage.CreateConnection();
        await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);

        var unacknowledged = await db.ErrorQueueEntries.CountAsync(e => e.AcknowledgedAt == null, cancellationToken).ConfigureAwait(false);
        return unacknowledged == 0
            ? new ErrorQueueCheck(HealthStatus.Healthy, null, 0)
            : new ErrorQueueCheck(HealthStatus.Degraded, $"{unacknowledged} messages in {settings.ErrorQueue} aren't acknowledged yet.", unacknowledged);
    }

    SecretsCheck CheckSecrets(DateTimeOffset now)
    {
        try
        {
            // Encrypting and decrypting a value proves the key ring can be read, as every delivery needs it to
            var protector = dataProtection.CreateProtector("Hikyaku.Health");
            if (protector.Unprotect(protector.Protect("health")) != "health")
            {
                return new SecretsCheck(HealthStatus.Unhealthy, "The key ring doesn't decrypt what it encrypts.", null);
            }

            var active = keyManager.GetAllKeys()
                .Where(key => !key.IsRevoked && key.ActivationDate <= now && key.ExpirationDate > now)
                .OrderByDescending(key => key.ActivationDate)
                .FirstOrDefault();

            return new SecretsCheck(HealthStatus.Healthy, null, active?.ExpirationDate);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogCheckFailed(logger, "secrets", exception);
            return new SecretsCheck(HealthStatus.Unhealthy, "The Data Protection key ring can't be read, so no delivery can decrypt its destination.", null);
        }
    }

    async Task<T> Guard<T>(Func<Task<T>> check, Func<HealthStatus, T> failed)
    {
        try
        {
            return await check().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCheckFailed(logger, typeof(T).Name, exception);
            return failed(HealthStatus.Unhealthy);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Check} health check failed")]
    static partial void LogCheckFailed(ILogger logger, string check, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking Hikyaku's health failed; trying again later")]
    static partial void LogFailed(ILogger logger, Exception exception);
}
