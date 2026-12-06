using System.Security.Claims;
using System.Text.Encodings.Web;
using Hikyaku.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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

/// <summary>
/// The claims that identify a user in the audit log, see docs/design.md section 5.7. They're Hikyaku's own, so the
/// API doesn't depend on which token claims the identity provider uses.
/// </summary>
static class ApiClaims
{
    public const string SubjectId = "hikyaku:subject_id";
    public const string SubjectName = "hikyaku:subject_name";
}

/// <summary>The identity Hikyaku adds to every authenticated user, with <see cref="ApiClaims"/> and roles.</summary>
static class ApiUser
{
    public static ClaimsIdentity Identity(string subjectId, string subjectName, IEnumerable<string> roles, string authenticationType) =>
        new(
            [
                new Claim(ApiClaims.SubjectId, subjectId),
                new Claim(ApiClaims.SubjectName, subjectName),
                .. roles.Select(role => new Claim(ClaimTypes.Role, role)),
            ],
            authenticationType,
            ApiClaims.SubjectName,
            ClaimTypes.Role);
}

static partial class ApiAuthentication
{
    public static void AddApiAuthentication(this IServiceCollection services, HikyakuSettings settings)
    {
        var authentication = settings.Authentication;
        if (!authentication.Enabled)
        {
            services.AddAuthentication(AuthenticationDisabledHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, AuthenticationDisabledHandler>(AuthenticationDisabledHandler.SchemeName, null);
        }
        else if (authentication.Source == AuthenticationSource.Explicit)
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options => ConfigureTokenValidation(options, authentication));
        }
        else
        {
            // Reading the identity provider from ServiceControl isn't built yet
            services.AddAuthentication(RefuseAllHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, RefuseAllHandler>(RefuseAllHandler.SchemeName, null);
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicies.Read, policy => policy.RequireRole(ApiRoles.Reader, ApiRoles.Writer, ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Write, policy => policy.RequireRole(ApiRoles.Writer, ApiRoles.Admin))
            .AddPolicy(ApiPolicies.Administer, policy => policy.RequireRole(ApiRoles.Admin));
    }

    static void ConfigureTokenValidation(JwtBearerOptions options, AuthenticationSettings authentication)
    {
        options.Authority = authentication.Authority!.OriginalString;
        options.Audience = authentication.Audience;
        options.RequireHttpsMetadata = authentication.RequireHttpsMetadata;

        // Claims keep the names they have in the token, so the configured claim names match them
        options.MapInboundClaims = false;

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                AddUser(context, authentication);
                return Task.CompletedTask;
            },
        };
    }

    /// <summary>
    /// Every change is recorded with the user who made it (section 5.7), so a token without the subject claims is
    /// refused. With role-based authorization off, every authenticated user is an admin, as in ServiceControl.
    /// </summary>
    static void AddUser(TokenValidatedContext context, AuthenticationSettings authentication)
    {
        var principal = context.Principal!;
        var subjectId = principal.FindFirst(authentication.SubjectIdClaim)?.Value;
        var subjectName = principal.FindFirst(authentication.SubjectNameClaim)?.Value;

        if (string.IsNullOrEmpty(subjectId) || string.IsNullOrEmpty(subjectName))
        {
            context.Fail($"The token must have the '{authentication.SubjectIdClaim}' and '{authentication.SubjectNameClaim}' claims, which identify the user in the audit log. Set Authentication:SubjectIdClaim and Authentication:SubjectNameClaim to claims the identity provider issues.");
            return;
        }

        var roles = authentication.RoleBasedAuthorizationEnabled ? TokenRoles.Read(principal, authentication.RolesClaim) : [ApiRoles.Admin];
        principal.AddIdentity(ApiUser.Identity(subjectId, subjectName, roles, JwtBearerDefaults.AuthenticationScheme));
    }

    public static void LogAuthenticationMode(this WebApplication app, HikyakuSettings settings)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Hikyaku.Api");
        var authentication = settings.Authentication;
        if (!authentication.Enabled)
        {
            LogAuthenticationDisabled(logger);
        }
        else if (authentication.Source == AuthenticationSource.Explicit)
        {
            LogValidatingTokens(logger, authentication.Authority!, authentication.Audience!);
            if (!authentication.RequireHttpsMetadata)
            {
                LogHttpsMetadataNotRequired(logger);
            }

            if (authentication.RoleBasedAuthorizationEnabled)
            {
                LogReadingRoles(logger, authentication.RolesClaim);
            }
            else
            {
                LogEveryUserIsAdmin(logger);
            }
        }
        else
        {
            LogApiClosed(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authentication is disabled: anyone who can reach Hikyaku can read and change its configuration. Use this for development only.")]
    static partial void LogAuthenticationDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The configuration API accepts access tokens issued by {Authority} for {Audience}")]
    static partial void LogValidatingTokens(ILogger logger, Uri authority, string audience);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authentication:RequireHttpsMetadata is false: the identity provider's metadata and signing keys can be read over plain HTTP. Use this for development only.")]
    static partial void LogHttpsMetadataNotRequired(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Roles are read from the {RolesClaim} token claim")]
    static partial void LogReadingRoles(ILogger logger, string rolesClaim);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Role-based authorization is disabled: every signed-in user is an admin and can create and delete destinations and rules. Set Authentication:RoleBasedAuthorizationEnabled to true to read roles from the token.")]
    static partial void LogEveryUserIsAdmin(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The configuration API refuses every request: this version of Hikyaku can't read the identity provider from ServiceControl yet. Set Authentication:Source to Explicit and configure Authentication:Authority and Authentication:Audience.")]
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
        var identity = ApiUser.Identity("anonymous", "Anonymous", [ApiRoles.Admin], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
