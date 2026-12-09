using Hikyaku.Configuration;
using Hikyaku.Delivery;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Messaging;

/// <summary>
/// Enabled destinations and their enabled rules, cached in memory, see docs/design.md section 6.2. The configuration
/// API invalidates the cache when it changes destinations or rules. Entries also expire after <see cref="MaxAge"/>,
/// for changes made directly in the database.
/// </summary>
sealed partial class RuleCache(HikyakuSettings settings, StorageConnectionFactory storage, TimeProvider timeProvider, ILogger<RuleCache> logger) : IDisposable
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

    readonly SemaphoreSlim loading = new(1, 1);
    volatile Snapshot? current;

    public async ValueTask<IReadOnlyList<DestinationRules>> Get(CancellationToken cancellationToken = default) =>
        (await GetSnapshot(cancellationToken).ConfigureAwait(false)).Destinations;

    /// <summary>The rate limits of the enabled destinations that have one, see docs/design.md section 3.5.</summary>
    public async ValueTask<IReadOnlyDictionary<Guid, RateLimit>> GetRateLimits(CancellationToken cancellationToken = default) =>
        (await GetSnapshot(cancellationToken).ConfigureAwait(false)).RateLimits;

    async ValueTask<Snapshot> GetSnapshot(CancellationToken cancellationToken)
    {
        if (current is { } snapshot && !IsExpired(snapshot))
        {
            return snapshot;
        }

        await loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (current is { } loaded && !IsExpired(loaded))
            {
                return loaded;
            }

            var fresh = await Load(cancellationToken).ConfigureAwait(false);
            current = fresh;
            return fresh;
        }
        finally
        {
            loading.Release();
        }
    }

    public void Invalidate() => current = null;

    public void Dispose() => loading.Dispose();

    bool IsExpired(Snapshot snapshot) => timeProvider.GetUtcNow() - snapshot.LoadedAt > MaxAge;

    async Task<Snapshot> Load(CancellationToken cancellationToken)
    {
        await using var connection = storage.CreateConnection();
        await using var db = HikyakuDbContext.Create(storage.Engine, settings.Database.Schema, connection, commandTimeout: settings.Database.CommandTimeout);

        var rows = await db.Destinations
            .AsNoTracking()
            .Where(d => d.Enabled)
            .Select(d => new
            {
                d.Id,
                d.RateLimit,
                Rules = d.Rules.Where(r => r.Enabled).Select(r => new { r.Id, r.EventTypes, r.EndpointPattern, r.MinimumSeverity }).ToList(),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new Snapshot(
            [.. rows.Select(d => new DestinationRules(d.Id, [.. d.Rules.Select(r => ToFilter(r.Id, r.EventTypes, r.EndpointPattern, r.MinimumSeverity)).OfType<RuleFilter>()]))],
            rows.Where(d => d.RateLimit is not null).ToDictionary(d => d.Id, d => d.RateLimit!),
            timeProvider.GetUtcNow());
    }

    RuleFilter? ToFilter(Guid ruleId, List<string> eventTypes, string? endpointPattern, string? minimumSeverity)
    {
        Severity? minimum = null;
        if (!string.IsNullOrEmpty(minimumSeverity))
        {
            if (!Enum.TryParse<Severity>(minimumSeverity, ignoreCase: true, out var parsed))
            {
                LogInvalidSeverity(logger, ruleId, minimumSeverity);
                return null;
            }

            minimum = parsed;
        }

        return new RuleFilter(eventTypes.ToHashSet(StringComparer.Ordinal), string.IsNullOrEmpty(endpointPattern) ? null : endpointPattern, minimum);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rule {RuleId} has an unknown minimum severity '{MinimumSeverity}' and is ignored")]
    static partial void LogInvalidSeverity(ILogger logger, Guid ruleId, string minimumSeverity);

    sealed record Snapshot(IReadOnlyList<DestinationRules> Destinations, IReadOnlyDictionary<Guid, RateLimit> RateLimits, DateTimeOffset LoadedAt);
}
