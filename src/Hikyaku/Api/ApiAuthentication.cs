using System.Security.Claims;
using System.Text.Encodings.Web;
using Hikyaku.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Hikyaku.Api;

/// <summary>ServiceControl's role names, see docs/design.md section 5.3.</summary>
static class ApiRoles
{
    public const string Reader = "reader";
    public const string Writer = "writer";
    public const string Admin = "admin";
}

/// <summary>
/// One policy per role. Each role includes the ones below it, so a policy accepts its role and every higher one.
/// </summary>
static class ApiPolicies
{
    public const string Read = "Hikyaku.Read";
    public const string Write = "Hikyaku.Write";
    public const string Administer = "Hikyaku.Administer";
}

/// <summary>The claims that identify a user in the audit log, see docs/design.md section 5.7.</summary>
static class ApiClaims
{
    public const string SubjectId = "sub";
    public const string SubjectName = "name";
}

static partial class ApiAuthentication
{
    public static void AddApiAuthentication(this IServiceCollection services, HikyakuSettings settings)
    {
        // OIDC comes in milestone 4. Until then the API is either open for development or closed.
        if (settings.Authentication.Enabled)
        {
            services.AddAuthentication(RefuseAllHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, RefuseAllHandler>(RefuseAllHandler.SchemeName, null);
        }
        else
        {
            services.AddAuthentication(AuthenticationDisabledHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, AuthenticationDisabledHandler>(AuthenticationDisabledHandler.SchemeName, null);
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicies.Read, policy => policy.RequireRole(ApiRoles.Reader, ApiRoles.Writer, ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Write, policy => policy.RequireRole(ApiRoles.Writer, ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Administer, policy => policy.RequireRole(ApiRoles.Admin));
    }

    public static void LogAuthenticationMode(this WebApplication app, HikyakuSettings settings)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hikyaku.Api");
        if (settings.Authentication.Enabled)
        {
            LogApiClosed(logger);
        }
        else
        {
            LogAuthenticationDisabled(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authentication is disabled: anyone who can reach Hikyaku can read and change its configuration. Use this for development only.")]
    static partial void LogAuthenticationDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The configuration API refuses every request: this version of Hikyaku can't validate OIDC tokens yet. Set Authentication:Enabled to false for development.")]
    static partial void LogApiClosed(ILogger logger);
}

/// <summary>Authenticates no one, so every API request gets 401.</summary>
sealed class RefuseAllHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Hikyaku.RefuseAll";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
}

/// <summary>
/// With authentication disabled, every request is an anonymous admin, as in ServiceControl (section 5.3).
/// </summary>
sealed class AuthenticationDisabledHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Hikyaku.AuthenticationDisabled";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ApiClaims.SubjectId, "anonymous"),
                new Claim(ApiClaims.SubjectName, "Anonymous"),
                new Claim(ClaimTypes.Role, ApiRoles.Admin),
            ],
            SchemeName,
            ApiClaims.SubjectName,
            ClaimTypes.Role);

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
