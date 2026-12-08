using Hikyaku.Api;

namespace Hikyaku.Ui;

/// <summary>
/// Serves the UI from <c>wwwroot</c>, with a fallback to <c>index.html</c> for its routes, and sets the security
/// headers of docs/design.md section 5.8 on every response. The UI's files are anonymous; the data comes from the API.
/// </summary>
static class SpaHosting
{
    /// <summary>Vite puts content-hashed files here, so they can be cached for good.</summary>
    const string AssetsPath = "/assets/";

    public static void UseSecurityHeaders(this WebApplication app, IdentityProvider? identityProvider)
    {
        var contentSecurityPolicy = ContentSecurityPolicy(identityProvider);

        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = contentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            return next(context);
        });

        if (!app.Environment.IsDevelopment())
        {
            // Only added to HTTPS responses
            app.UseHsts();
        }
    }

    /// <summary>
    /// Scripts, styles and data from Hikyaku only. The identity provider is allowed for the token requests and for
    /// the hidden frame that renews tokens when refresh tokens aren't allowed (section 5.2). Only Hikyaku may frame
    /// its pages: that hidden frame ends on Hikyaku's renewal page, so <c>'none'</c> would block it.
    /// </summary>
    internal static string ContentSecurityPolicy(IdentityProvider? identityProvider)
    {
        var signIn = identityProvider?.SignIn.Authority is { } authority && Uri.TryCreate(authority, UriKind.Absolute, out var url)
            ? " " + url.GetLeftPart(UriPartial.Authority)
            : "";

        return string.Join("; ",
            "default-src 'self'",
            $"connect-src 'self'{signIn}",
            $"frame-src 'self'{signIn}",
            "img-src 'self' data:",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'self'",
            "frame-ancestors 'self'");
    }

    public static void UseSpaFiles(this WebApplication app) =>
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments(AssetsPath.TrimEnd('/'), StringComparison.Ordinal)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });

    /// <summary>
    /// Paths that don't look like files get <c>index.html</c>, so the UI's routes survive a reload. Unknown API and
    /// health paths still get a 404.
    /// </summary>
    public static void MapSpaFallback(this WebApplication app)
    {
        app.MapFallback("/api/{**path}", () => Results.NotFound()).AllowAnonymous();
        app.MapFallback("/health/{**path}", () => Results.NotFound()).AllowAnonymous();
        app.MapFallbackToFile("index.html", new StaticFileOptions
        {
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
        }).AllowAnonymous();
    }
}
