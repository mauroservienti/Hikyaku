using Hikyaku.Delivery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.Destinations;

/// <summary><c>/api/destinations</c>, see docs/design.md section 7.</summary>
static class DestinationEndpoints
{
    public const string GetRouteName = "GetDestination";

    public static void MapDestinations(this RouteGroupBuilder api)
    {
        var destinations = api.MapGroup("/destinations");

        destinations.MapGet("/", List).RequireAuthorization(ApiPolicies.Read);
        destinations.MapGet("/{id:guid}", Get).WithName(GetRouteName).RequireAuthorization(ApiPolicies.Read);
    }

    static async Task<Ok<DestinationResponse[]>> List(ApiDatabase database, DestinationSecrets secrets, CancellationToken cancellationToken)
    {
        var destinations = await database.Context.Destinations.AsNoTracking().OrderBy(d => d.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(destinations.Select(d => DestinationResponse.From(d, secrets)).ToArray());
    }

    static async Task<Results<Ok<DestinationResponse>, NotFound>> Get(Guid id, ApiDatabase database, DestinationSecrets secrets, CancellationToken cancellationToken)
    {
        var destination = await database.Context.Destinations.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false);
        return destination is null ? TypedResults.NotFound() : TypedResults.Ok(DestinationResponse.From(destination, secrets));
    }
}
