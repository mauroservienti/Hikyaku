using Hikyaku.Configuration;
using Hikyaku.Storage;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.AuditLog;

/// <summary>
/// Deletes audit log entries older than <see cref="AuditLogSettings.Retention"/>, see docs/design.md section 5.7.
/// Runs at startup and then every <see cref="Interval"/>. A failed run is logged and tried again next time.
/// When <see cref="AuditLogSettings.CleanupEnabled"/> is false it logs that once and stops.
/// </summary>
sealed partial class AuditLogCleanup(HikyakuSettings settings, StorageConnectionFactory storage, TimeProvider timeProvider, ILogger<AuditLogCleanup> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public async Task<int> DeleteExpired(CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow() - settings.AuditLog.Retention;

        await using var connection = storage.CreateConnection();
        await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);
        return await db.AuditLog.Where(e => e.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.AuditLog.CleanupEnabled)
        {
            LogDisabled(logger);
            return;
        }

        using var timer = new PeriodicTimer(Interval, timeProvider);
        do
        {
            try
            {
                var deleted = await DeleteExpired(stoppingToken).ConfigureAwait(false);
                if (deleted > 0)
                {
                    LogDeleted(logger, deleted, settings.AuditLog.Retention);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} audit log entries older than {Retention}")]
    static partial void LogDeleted(ILogger logger, int count, TimeSpan retention);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Audit log cleanup is disabled: entries are kept until something else deletes them")]
    static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleting expired audit log entries failed; trying again later")]
    static partial void LogFailed(ILogger logger, Exception exception);
}
