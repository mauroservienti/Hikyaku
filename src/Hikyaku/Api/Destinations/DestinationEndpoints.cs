using System.Security.Claims;
using Hikyaku.Delivery;
using Hikyaku.Messaging;
using Hikyaku.Storage;
using Hikyaku.Storage.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Hikyaku.Api.Destinations;

/// <summary><c>/api/destinations</c>, see docs/design.md section 7.</summary>
static partial class DestinationEndpoints
{
    public const string GetRouteName = "GetDestination";

    public static void MapDestinations(this RouteGroupBuilder api)
    {
        var destinations = api.MapGroup("/destinations");

        destinations.MapGet("/", List).RequireAuthorization(ApiPolicies.Read);
        destinations.MapGet("/{id:guid}", Get).WithName(GetRouteName).RequireAuthorization(ApiPolicies.Read);
        destinations.MapPost("/", Create).RequireAuthorization(ApiPolicies.Administer);
        destinations.MapPut("/{id:guid}", Update).RequireAuthorization(ApiPolicies.Write);
        destinations.MapDelete("/{id:guid}", Delete).RequireAuthorization(ApiPolicies.Administer);
        destinations.MapPost("/{id:guid}/test", Test).RequireAuthorization(ApiPolicies.Write);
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

    static async Task<Results<CreatedAtRoute<DestinationResponse>, ValidationProblem, ProblemHttpResult>> Create(
        DestinationRequest request,
        ClaimsPrincipal user,
        ApiDatabase database,
        DestinationEditor editor,
        AuditTrail audit,
        DestinationSecrets secrets,
        RuleCache rules,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var destination = new Destination { Id = Guid.NewGuid(), Name = "", EncryptedUrl = "", CreatedAt = now, UpdatedAt = now };
        if (editor.Apply(request, destination, creating: true, out var changedFields) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        database.Context.Destinations.Add(destination);
        audit.Add(user, AuditAction.Created, nameof(Destination), destination.Id.ToString(), changedFields);
        if (await TrySave(audit, destination, cancellationToken).ConfigureAwait(false) is { } conflict)
        {
            return conflict;
        }

        rules.Invalidate();
        return TypedResults.CreatedAtRoute(DestinationResponse.From(destination, secrets), GetRouteName, new { id = destination.Id });
    }

    static async Task<Results<Ok<DestinationResponse>, NotFound, ValidationProblem, ProblemHttpResult>> Update(
        Guid id,
        DestinationRequest request,
        ClaimsPrincipal user,
        ApiDatabase database,
        DestinationEditor editor,
        AuditTrail audit,
        DestinationSecrets secrets,
        RuleCache rules,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var destination = await database.Context.Destinations.SingleOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false);
        if (destination is null)
        {
            return TypedResults.NotFound();
        }

        if (editor.Apply(request, destination, creating: false, out var changedFields) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // An update that changes nothing isn't a change: no audit entry, and UpdatedAt stays
        if (changedFields.Count > 0)
        {
            destination.UpdatedAt = timeProvider.GetUtcNow();
            audit.Add(user, AuditAction.Updated, nameof(Destination), destination.Id.ToString(), changedFields);
            if (await TrySave(audit, destination, cancellationToken).ConfigureAwait(false) is { } conflict)
            {
                return conflict;
            }

            rules.Invalidate();
        }

        return TypedResults.Ok(DestinationResponse.From(destination, secrets));
    }

    static async Task<Results<NoContent, NotFound>> Delete(
        Guid id,
        ClaimsPrincipal user,
        ApiDatabase database,
        AuditTrail audit,
        RuleCache rules,
        CancellationToken cancellationToken)
    {
        var destination = await database.Context.Destinations.SingleOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false);
        if (destination is null)
        {
            return TypedResults.NotFound();
        }

        // The database deletes the destination's rules with it. Queued deliveries to it are skipped when handled.
        database.Context.Destinations.Remove(destination);
        audit.Add(user, AuditAction.Deleted, nameof(Destination), destination.Id.ToString(), []);
        await audit.SaveChanges(cancellationToken).ConfigureAwait(false);

        rules.Invalidate();
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Sends a sample notification marked <c>"test": true</c> and answers with what happened. It's sent once, with no
    /// retries, even to a disabled destination, and isn't recorded in the delivery log.
    /// </summary>
    static async Task<Results<Ok<TestNotificationResponse>, NotFound>> Test(
        Guid id,
        ApiDatabase database,
        DestinationSender sender,
        NotificationFactory notifications,
        ILogger<TestNotificationResponse> logger,
        CancellationToken cancellationToken)
    {
        var destination = await database.Context.Destinations.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false);
        if (destination is null)
        {
            return TypedResults.NotFound();
        }

        var notification = notifications.Sample();
        var result = await sender.Send(destination, notification, cancellationToken).ConfigureAwait(false);
        LogTestSent(logger, notification.NotificationId, destination.Id, result.Outcome, result.ErrorCategory);

        return TypedResults.Ok(new TestNotificationResponse(notification.NotificationId, result.Outcome, result.HttpStatus, result.ErrorCategory, result.DurationMs));
    }

    static async Task<ProblemHttpResult?> TrySave(AuditTrail audit, Destination destination, CancellationToken cancellationToken)
    {
        try
        {
            await audit.SaveChanges(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateException exception) when (StorageErrors.IsUniqueViolation(exception))
        {
            return TypedResults.Problem($"A destination named '{destination.Name}' already exists.", statusCode: StatusCodes.Status409Conflict);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Test notification {NotificationId} sent to destination {DestinationId}: {Outcome} {ErrorCategory}")]
    static partial void LogTestSent(ILogger logger, Guid notificationId, Guid destinationId, SendOutcome outcome, string? errorCategory);
}

/// <param name="Outcome">Delivered, Rejected (4xx or redirect), Blocked (not sent) or Failed (5xx, timeout or unreachable).</param>
/// <param name="ErrorCategory">Why it wasn't delivered, e.g. <c>ClientError</c>, <c>SsrfGuard</c> or <c>Timeout</c>.</param>
sealed record TestNotificationResponse(Guid NotificationId, SendOutcome Outcome, int? HttpStatus, string? ErrorCategory, int? DurationMs);
