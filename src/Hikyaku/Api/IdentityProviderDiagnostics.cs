using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Hikyaku.Api;

/// <summary>
/// Says in Hikyaku's log why access tokens can't be validated, see docs/deployment.md, "Sign-in settings". When the
/// identity provider's metadata can't be read, validation fails with an issuer error that hides the cause (IDX10204):
/// IdentityModel writes the cause to its own event source, not to Hikyaku's log, and hides addresses and issuers in its
/// messages.
/// </summary>
/// <remarks>
/// It reads the metadata with its own request rather than through the token validation's configuration manager, so it
/// can't interfere with validation, and it does so at most once per <see cref="ReportInterval"/>: refused tokens come
/// from anyone, and mustn't each cause a request to the identity provider.
/// </remarks>
sealed partial class IdentityProviderDiagnostics(IOptionsMonitor<JwtBearerOptions> options, TimeProvider timeProvider, ILogger<IdentityProviderDiagnostics> logger)
    : BackgroundService
{
    public static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(1);

    long nextCheck;

    /// <summary>Reads the metadata once at startup, so a wrong authority shows in the log before anyone signs in.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var bearer = options.Get(JwtBearerDefaults.AuthenticationScheme);
        var metadata = await Read(bearer, stoppingToken);
        if (metadata.Issuer is not null)
        {
            LogMetadataRead(logger, bearer.MetadataAddress!, metadata.Issuer);
        }
        else if (TakeTurn())
        {
            LogMetadataUnreadable(logger, bearer.MetadataAddress!, metadata.Problem!);
        }
    }

    /// <summary>
    /// Explains a token refused because of its issuer, which is what a wrong authority causes. Other refusals, such
    /// as an expired token, are left to ASP.NET Core's own log, which says why.
    /// </summary>
    public async Task Explain(AuthenticationFailedContext context)
    {
        if (context.Exception is not SecurityTokenInvalidIssuerException invalidIssuer || !TakeTurn())
        {
            return;
        }

        var bearer = context.Options;
        var metadata = await Read(bearer, context.HttpContext.RequestAborted);
        if (metadata.Issuer is null)
        {
            LogMetadataUnreadable(logger, bearer.MetadataAddress!, metadata.Problem!);
        }
        else if (invalidIssuer.InvalidIssuer is { } tokenIssuer && tokenIssuer != metadata.Issuer)
        {
            LogIssuerNotAccepted(logger, tokenIssuer, metadata.Issuer, bearer.MetadataAddress!);
        }
    }

    /// <summary>The issuer the metadata names, or what's wrong with it.</summary>
    static async Task<(string? Issuer, string? Problem)> Read(JwtBearerOptions bearer, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await bearer.Backchannel.GetAsync(new Uri(bearer.MetadataAddress!), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"it returned HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("issuer", out var issuer)
                && issuer.ValueKind == JsonValueKind.String
                ? (issuer.GetString(), null)
                : (null, "the response has no issuer, so it isn't OpenID Connect metadata");
        }
        catch (HttpRequestException exception)
        {
            return (null, exception.Message);
        }
        catch (JsonException)
        {
            return (null, "the response isn't JSON, so it isn't OpenID Connect metadata");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "the request timed out");
        }
    }

    /// <summary>
    /// Whether the caller may read the metadata and log now. Anyone can send refused tokens, as often as they like:
    /// without a limit, each would cost a request to the identity provider and a warning in the log. Of concurrent
    /// callers, the compare-exchange lets only one through.
    /// </summary>
    bool TakeTurn()
    {
        var now = timeProvider.GetUtcNow().UtcTicks;
        var next = Interlocked.Read(ref nextCheck);
        return now >= next && Interlocked.CompareExchange(ref nextCheck, now + ReportInterval.Ticks, next) == next;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Read the identity provider's metadata from {MetadataAddress}: access tokens must be issued by {Issuer}")]
    static partial void LogMetadataRead(ILogger logger, string metadataAddress, string issuer);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Access tokens can't be validated, so every API call returns 401: the identity provider's metadata at {MetadataAddress} can't be read, because {Reason}. Check that Hikyaku can reach that address. If ServiceControl sets Authentication.ServicePulse.Authority, that's where users sign in, and Hikyaku may not reach it: set Authentication:Authority (HIKYAKU_AUTHENTICATION_AUTHORITY) to ServiceControl's Authentication.Authority. See \"Sign-in settings\" in docs/deployment.md.")]
    static partial void LogMetadataUnreadable(ILogger logger, string metadataAddress, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An access token issued by {TokenIssuer} was refused: Hikyaku accepts tokens issued by {AcceptedIssuer}, as the metadata at {MetadataAddress} says. Set Authentication:Authority (HIKYAKU_AUTHENTICATION_AUTHORITY) to the authority whose tokens ServiceControl accepts, its Authentication.Authority. See \"Sign-in settings\" in docs/deployment.md.")]
    static partial void LogIssuerNotAccepted(ILogger logger, string tokenIssuer, string acceptedIssuer, string metadataAddress);
}
