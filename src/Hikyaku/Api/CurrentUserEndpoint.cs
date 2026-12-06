using System.Security.Claims;

namespace Hikyaku.Api;

/// <summary>
/// <c>GET /api/me</c>: who the API takes the caller to be, and with which roles, so the UI can hide what the user
/// can't do (docs/design.md section 8). The roles are the ones Hikyaku derived from the token, see section 5.3, so the
/// UI doesn't have to know which claim holds them. Any signed-in user may ask, even one without a role.
/// </summary>
static class CurrentUserEndpoint
{
    public static void MapCurrentUser(this RouteGroupBuilder api) =>
        api.MapGet("/me", Get).RequireAuthorization();

    static CurrentUser Get(ClaimsPrincipal user)
    {
        // Only the roles Hikyaku added: the token's own role claims are left as they are
        var hikyaku = user.Identities.FirstOrDefault(identity => identity.HasClaim(claim => claim.Type == ApiClaims.SubjectId));
        string[] roles = [.. new[] { ApiRoles.Reader, ApiRoles.Writer, ApiRoles.Admin }.Where(role => hikyaku?.HasClaim(ClaimTypes.Role, role) ?? false)];

        return new CurrentUser(
            user.FindFirst(ApiClaims.SubjectId)?.Value ?? "",
            user.FindFirst(ApiClaims.SubjectName)?.Value ?? "",
            roles);
    }
}

/// <param name="Roles">ServiceControl's role names the user has, see section 5.3. Empty when the user has none.</param>
sealed record CurrentUser(string SubjectId, string Name, string[] Roles);
