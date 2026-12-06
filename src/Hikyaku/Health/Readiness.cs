using Hikyaku.Storage;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Hikyaku.Health;

/// <summary>
/// The orchestrator probes, see docs/design.md section 7: <c>/health</c> answers while the process runs, and
/// <c>/health/ready</c> once the endpoint has started and while the database is reachable. Both are anonymous and
/// return only a status.
/// </summary>
static class Readiness
{
    const string Tag = "ready";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static void AddReadinessChecks(this IServiceCollection services) =>
        services.AddHealthChecks()
            .AddCheck<EndpointStartedCheck>("endpoint", tags: [Tag], timeout: Timeout)
            .AddCheck<DatabaseReachableCheck>("database", tags: [Tag], timeout: Timeout);

    public static void MapProbes(this WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok()).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(Tag) }).AllowAnonymous();
    }
}

/// <summary>
/// Healthy once every hosted service has started, the NServiceBus endpoint included: until then no message is
/// processed.
/// </summary>
sealed class EndpointStartedCheck(IHostApplicationLifetime lifetime) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(lifetime.ApplicationStarted.IsCancellationRequested
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The endpoint hasn't started yet."));
}

/// <summary>Healthy when a connection to the database opens and answers a query.</summary>
sealed class DatabaseReachableCheck(StorageConnectionFactory storage) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = storage.CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is System.Data.Common.DbException or InvalidOperationException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("The database isn't reachable.", exception);
        }
    }
}
