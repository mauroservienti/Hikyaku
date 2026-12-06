using Hikyaku.Health;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hikyaku.Api;

/// <summary><c>/api/health-report</c>, see docs/design.md section 7.1.</summary>
static class HealthReportEndpoint
{
    public static void MapHealthReport(this RouteGroupBuilder api) =>
        api.MapGet("/health-report", Get).RequireAuthorization(ApiPolicies.Read);

    /// <summary>The last report of the checks that run in the background.</summary>
    static async Task<Ok<HealthReport>> Get(HealthMonitor monitor, CancellationToken cancellationToken) =>
        TypedResults.Ok(await monitor.Current(cancellationToken).ConfigureAwait(false));
}
