using System.Security.Claims;
using Hikyaku.Messaging;
using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.Rules;

/// <summary><c>/api/rules</c>, see docs/design.md section 7.</summary>
static class RuleEndpoints
{
    public const string GetRouteName = "GetRule";

    public static void MapRules(this RouteGroupBuilder api)
    {
        var rules = api.MapGroup("/rules");

        rules.MapGet("/", List).RequireAuthorization(ApiPolicies.Read);
        rules.MapGet("/{id:guid}", Get).WithName(GetRouteName).RequireAuthorization(ApiPolicies.Read);
        rules.MapPost("/", Create).RequireAuthorization(ApiPolicies.Administer);
        rules.MapPut("/{id:guid}", Update).RequireAuthorization(ApiPolicies.Write);
        rules.MapDelete("/{id:guid}", Delete).RequireAuthorization(ApiPolicies.Administer);
    }

    /// <param name="destination">Only the rules of this destination.</param>
    static async Task<Ok<RuleResponse[]>> List(Guid? destination, ApiDatabase database, CancellationToken cancellationToken)
    {
        var query = database.Context.Rules.AsNoTracking();
        if (destination is { } destinationId)
        {
            query = query.Where(r => r.DestinationId == destinationId);
        }

        var rules = await query.OrderBy(r => r.DestinationId).ThenBy(r => r.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(rules.Select(RuleResponse.From).ToArray());
    }

    static async Task<Results<Ok<RuleResponse>, NotFound>> Get(Guid id, ApiDatabase database, CancellationToken cancellationToken)
    {
        var rule = await database.Context.Rules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        return rule is null ? TypedResults.NotFound() : TypedResults.Ok(RuleResponse.From(rule));
    }

    static async Task<Results<CreatedAtRoute<RuleResponse>, ValidationProblem>> Create(
        RuleRequest request,
        ClaimsPrincipal user,
        ApiDatabase database,
        AuditTrail audit,
        RuleCache cache,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var rule = new Rule { Id = Guid.NewGuid(), CreatedAt = now, UpdatedAt = now };
        var destinationExists = await DestinationExists(database, request.DestinationId, cancellationToken).ConfigureAwait(false);
        if (RuleEditor.Apply(request, rule, creating: true, destinationExists, out var changedFields) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        database.Context.Rules.Add(rule);
        audit.Add(user, AuditAction.Created, nameof(Rule), rule.Id.ToString(), changedFields);
        await audit.SaveChanges(cancellationToken).ConfigureAwait(false);

        cache.Invalidate();
        return TypedResults.CreatedAtRoute(RuleResponse.From(rule), GetRouteName, new { id = rule.Id });
    }

    static async Task<Results<Ok<RuleResponse>, NotFound, ValidationProblem>> Update(
        Guid id,
        RuleRequest request,
        ClaimsPrincipal user,
        ApiDatabase database,
        AuditTrail audit,
        RuleCache cache,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var rule = await database.Context.Rules.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        if (rule is null)
        {
            return TypedResults.NotFound();
        }

        var destinationExists = await DestinationExists(database, request.DestinationId, cancellationToken).ConfigureAwait(false);
        if (RuleEditor.Apply(request, rule, creating: false, destinationExists, out var changedFields) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // An update that changes nothing isn't a change: no audit entry, and UpdatedAt stays
        if (changedFields.Count > 0)
        {
            rule.UpdatedAt = timeProvider.GetUtcNow();
            audit.Add(user, AuditAction.Updated, nameof(Rule), rule.Id.ToString(), changedFields);
            await audit.SaveChanges(cancellationToken).ConfigureAwait(false);

            cache.Invalidate();
        }

        return TypedResults.Ok(RuleResponse.From(rule));
    }

    static async Task<Results<NoContent, NotFound>> Delete(
        Guid id,
        ClaimsPrincipal user,
        ApiDatabase database,
        AuditTrail audit,
        RuleCache cache,
        CancellationToken cancellationToken)
    {
        var rule = await database.Context.Rules.SingleOrDefaultAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false);
        if (rule is null)
        {
            return TypedResults.NotFound();
        }

        database.Context.Rules.Remove(rule);
        audit.Add(user, AuditAction.Deleted, nameof(Rule), rule.Id.ToString(), []);
        await audit.SaveChanges(cancellationToken).ConfigureAwait(false);

        cache.Invalidate();
        return TypedResults.NoContent();
    }

    static async Task<bool> DestinationExists(ApiDatabase database, Guid? id, CancellationToken cancellationToken) =>
        id is { } destinationId && await database.Context.Destinations.AnyAsync(d => d.Id == destinationId, cancellationToken).ConfigureAwait(false);
}
