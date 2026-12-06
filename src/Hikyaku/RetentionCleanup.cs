using Hikyaku.Configuration;
using Hikyaku.Storage;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku;

/// <summary>
/// Deletes expired rows, see docs/design.md section 4.7: failed-message subject state, the delivery log, acknowledged
/// error-queue entries and the audit log. Runs at startup and then every <see cref="CleanupSettings.Interval"/>. A
/// failed run is logged and tried again next time. The outbox cleans up after itself.
/// </summary>
sealed partial class RetentionCleanup(HikyakuSettings settings, StorageConnectionFactory storage, TimeProvider timeProvider, ILogger<RetentionCleanup> logger) : BackgroundService
{
    /// <summary>
    /// One statement per table, each in its own transaction, so a large delete doesn't hold locks on the others.
    /// </summary>
    public async Task<DeletedRows> DeleteExpired(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();

        await using var connection = storage.CreateConnection();
        await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);

        // Endpoint and custom-check rows are few and are kept (section 3.3)
        var subjectStateCutoff = now - settings.SubjectState.Retention;
        var subjectStates = await db.SubjectStates
            .Where(s => s.Kind == SubjectStateTracker.FailedMessageKind && s.UpdatedAt < subjectStateCutoff)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var deliveryLogCutoff = now - settings.DeliveryLog.Retention;
        var deliveries = await db.DeliveryLog.Where(d => d.RecordedAt < deliveryLogCutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        // Unacknowledged entries stay until someone deals with them (section 3.6)
        var errorQueueEntries = await db.ErrorQueueEntries.Where(e => e.AcknowledgedAt < deliveryLogCutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var auditLogEntries = 0;
        if (settings.AuditLog.CleanupEnabled)
        {
            var auditLogCutoff = now - settings.AuditLog.Retention;
            auditLogEntries = await db.AuditLog.Where(e => e.OccurredAt < auditLogCutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return new DeletedRows(subjectStates, deliveries, errorQueueEntries, auditLogEntries);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.AuditLog.CleanupEnabled)
        {
            LogAuditLogCleanupDisabled(logger);
        }

        using var timer = new PeriodicTimer(settings.Cleanup.Interval, timeProvider);
        do
        {
            try
            {
                var deleted = await DeleteExpired(stoppingToken).ConfigureAwait(false);
                if (deleted.Total > 0)
                {
                    LogDeleted(logger, deleted.SubjectStates, deleted.Deliveries, deleted.ErrorQueueEntries, deleted.AuditLogEntries);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted expired rows: {SubjectStates} failed-message states, {Deliveries} deliveries, {ErrorQueueEntries} acknowledged error-queue entries, {AuditLogEntries} audit log entries")]
    static partial void LogDeleted(ILogger logger, int subjectStates, int deliveries, int errorQueueEntries, int auditLogEntries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit log cleanup is disabled: entries are kept until something else deletes them")]
    static partial void LogAuditLogCleanupDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting expired rows failed; trying again later")]
    static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>How many rows a cleanup run deleted, per table.</summary>
sealed record DeletedRows(int SubjectStates, int Deliveries, int ErrorQueueEntries, int AuditLogEntries)
{
    public int Total => SubjectStates + Deliveries + ErrorQueueEntries + AuditLogEntries;
}
