using System.ComponentModel.DataAnnotations;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Storage;
using Microsoft.Extensions.Options;

namespace Hikyaku.Configuration;

/// <summary>
/// Settings bound from the <c>Hikyaku</c> configuration section, see docs/design.md sections 4.2 and 4.7.
/// </summary>
public sealed class HikyakuSettings : IValidatableObject
{
    public const string SectionName = "Hikyaku";

    [Required]
    public string TransportType { get; set; } = "";

    public string? ConnectionString { get; set; }

    public bool IncludeLearningTransport { get; set; }

    /// <summary>Transport-specific settings that don't fit in the connection string, see docs/design.md section 4.4.</summary>
    public TransportSpecificSettings Transport { get; set; } = new();

    [Required]
    public string EndpointName { get; set; } = "Hikyaku";

    [Required]
    public string ErrorQueue { get; set; } = "hikyaku.error";

    [Required]
    public string ServiceControlErrorQueue { get; set; } = "error";

    [Range(1, 1000)]
    public int MaximumConcurrencyLevel { get; set; } = 4;

    [Required]
    public DatabaseEngine? StorageType { get; set; }

    [ValidateObjectMembers]
    public DatabaseSettings Database { get; set; } = new();

    [ValidateObjectMembers]
    public OutboxSettings Outbox { get; set; } = new();

    [ValidateObjectMembers]
    public OutboundSettings Outbound { get; set; } = new();

    /// <summary>When set, payloads link to ServicePulse 2.x, see docs/design.md section 6.4.</summary>
    public Uri? ServicePulseUrl { get; set; }

    public ServiceControlSettings ServiceControl { get; set; } = new();

    public DataProtectionSettings DataProtection { get; set; } = new();

    [ValidateObjectMembers]
    public AuthenticationSettings Authentication { get; set; } = new();

    [ValidateObjectMembers]
    public ForwardedHeadersSettings ForwardedHeaders { get; set; } = new();

    [ValidateObjectMembers]
    public SubjectStateSettings SubjectState { get; set; } = new();

    [ValidateObjectMembers]
    public DeliveryLogSettings DeliveryLog { get; set; } = new();

    [ValidateObjectMembers]
    public AuditLogSettings AuditLog { get; set; } = new();

    [ValidateObjectMembers]
    public CleanupSettings Cleanup { get; set; } = new();

    [ValidateObjectMembers]
    public HealthSettings Health { get; set; } = new();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Authentication.Enabled || Authentication.Source != AuthenticationSource.ServiceControl)
        {
            yield break;
        }

        var url = ServiceControl.Url;
        if (url is null)
        {
            yield return new ValidationResult("ServiceControl:Url is required to read the identity provider from ServiceControl. Set Authentication:Source to Explicit to configure it in Hikyaku instead.", ["ServiceControl.Url"]);
        }
        else if (!url.IsAbsoluteUri)
        {
            yield return new ValidationResult("ServiceControl:Url must be an absolute URL.", ["ServiceControl.Url"]);
        }
        else if (url.Scheme != Uri.UriSchemeHttps && Authentication.RequireHttpsMetadata)
        {
            yield return new ValidationResult("ServiceControl:Url must use HTTPS, since the identity provider is read from it. Set Authentication:RequireHttpsMetadata to false for development.", ["ServiceControl.Url"]);
        }
    }
}

/// <summary>
/// How Hikyaku trusts a reverse proxy's <c>X-Forwarded-*</c> headers, with ServiceControl's names and defaults, see
/// docs/design.md section 5.8.
/// </summary>
public sealed class ForwardedHeadersSettings : IValidatableObject
{
    public bool Enabled { get; set; } = true;

    /// <summary>Trusts the headers from any client, as ServiceControl does by default. Off when proxies are listed.</summary>
    public bool TrustAllProxies { get; set; } = true;

    /// <summary>IP addresses of trusted proxies, separated by commas or semicolons.</summary>
    public string? KnownProxies { get; set; }

    /// <summary>Networks of trusted proxies in CIDR notation, e.g. <c>10.0.0.0/8</c>, separated by commas or semicolons.</summary>
    public string? KnownNetworks { get; set; }

    public IReadOnlyList<System.Net.IPAddress> Proxies =>
        [.. Split(KnownProxies).Select(value => System.Net.IPAddress.TryParse(value, out var address) ? address : null).OfType<System.Net.IPAddress>()];

    public IReadOnlyList<System.Net.IPNetwork> Networks =>
        [.. Split(KnownNetworks).Select(value => System.Net.IPNetwork.TryParse(value, out var network) ? network : (System.Net.IPNetwork?)null).OfType<System.Net.IPNetwork>()];

    /// <summary>Listing proxies or networks turns off <see cref="TrustAllProxies"/>, as in ServiceControl.</summary>
    public bool TrustsAllProxies => TrustAllProxies && Split(KnownProxies).Length == 0 && Split(KnownNetworks).Length == 0;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var value in Split(KnownProxies).Where(value => !System.Net.IPAddress.TryParse(value, out _)))
        {
            yield return new ValidationResult($"ForwardedHeaders:KnownProxies has '{value}', which isn't an IP address.", [nameof(KnownProxies)]);
        }

        foreach (var value in Split(KnownNetworks).Where(value => !System.Net.IPNetwork.TryParse(value, out _)))
        {
            yield return new ValidationResult($"ForwardedHeaders:KnownNetworks has '{value}', which isn't a network in CIDR notation, such as 10.0.0.0/8.", [nameof(KnownNetworks)]);
        }
    }

    static string[] Split(string? value) => SettingValues.Split(value);
}

/// <summary>See docs/design.md section 4.4.</summary>
public sealed class TransportSpecificSettings
{
    // Named as ServiceControl names it: ServiceControl_Transport_ASBS_Topology
#pragma warning disable CA1707
    public AzureServiceBusSettings ASBS { get; set; } = new();
#pragma warning restore CA1707
}

public sealed class AzureServiceBusSettings
{
    /// <summary>ServiceControl's custom topology JSON, the value of <c>ServiceControl_Transport_ASBS_Topology</c>.</summary>
    public string? Topology { get; set; }
}

/// <summary>The primary ServiceControl instance, see docs/design.md section 5.2.</summary>
public sealed class ServiceControlSettings
{
    /// <summary>Its base URL, e.g. <c>https://servicecontrol.example.com:33333</c>.</summary>
    public Uri? Url { get; set; }
}

/// <summary>See docs/design.md sections 3.3 and 4.7.</summary>
public sealed class SubjectStateSettings
{
    /// <summary>
    /// How long the state of a failed message is kept after its last event. Endpoint and custom-check states are kept.
    /// </summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(45);
}

/// <summary>See docs/design.md sections 3.6 and 4.7.</summary>
public sealed class DeliveryLogSettings
{
    /// <summary>How long deliveries, and acknowledged error-queue entries, are kept.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(30);
}

/// <summary>See docs/design.md section 4.7.</summary>
public sealed class CleanupSettings
{
    /// <summary>How often expired rows are deleted.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>See docs/design.md section 7.1.</summary>
public sealed class HealthSettings
{
    /// <summary>How long without any event from ServiceControl before the health report notes that it's quiet.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "365.00:00:00")]
    public TimeSpan NoEventsWarningAfter { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How many failed deliveries in a row to one destination before the health report is degraded.</summary>
    [Range(1, 1000)]
    public int ConsecutiveFailuresWarning { get; set; } = 5;

    /// <summary>
    /// How long ServiceControl may not answer before Hikyaku notifies <c>ServiceControlUnreachable</c>, see
    /// docs/design.md section 3.7. Zero notifies at the first check it doesn't answer.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00", "1.00:00:00")]
    public TimeSpan ServiceControlUnreachableAfter { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>See docs/design.md section 5.8.</summary>
public sealed class AuditLogSettings
{
    /// <summary>How long configuration changes are kept. Older entries are deleted.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(365);

    /// <summary>
    /// When false, Hikyaku never deletes audit log entries, and <see cref="Retention"/> is ignored. For teams whose own
    /// tools read the table and decide when entries go.
    /// </summary>
    public bool CleanupEnabled { get; set; } = true;
}

/// <summary>Who may call the configuration API, see docs/design.md section 5.2.</summary>
public sealed class AuthenticationSettings : IValidatableObject
{
    /// <summary>When false, every request is an anonymous admin. For development only.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Where the identity provider settings come from.</summary>
    public AuthenticationSource Source { get; set; } = AuthenticationSource.ServiceControl;

    /// <summary>
    /// The OIDC issuer that signs access tokens. Required when <see cref="Source"/> is <c>Explicit</c>; otherwise it
    /// pins the value read from ServiceControl, which is recommended in production.
    /// </summary>
    public Uri? Authority { get; set; }

    /// <summary>
    /// The audience access tokens must be issued for. Required when <see cref="Source"/> is <c>Explicit</c>; otherwise
    /// it overrides the value read from ServiceControl.
    /// </summary>
    public string? Audience { get; set; }

    /// <summary>Refuses an authority without HTTPS. Turn off for development only.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>How the UI signs users in. With ServiceControl as the source, each value overrides ServicePulse's.</summary>
    [ValidateObjectMembers]
    public SpaSettings Spa { get; set; } = new();

    /// <summary>
    /// Reads the user's roles from the token. When false, the default as in ServiceControl, every signed-in user is
    /// an admin.
    /// </summary>
    public bool RoleBasedAuthorizationEnabled { get; set; }

    /// <summary>
    /// The token claim with the user's roles: a claim name, or a dotted path into a JSON object claim such as
    /// <c>realm_access.roles</c>. ServiceControl's default.
    /// </summary>
    [Required]
    public string RolesClaim { get; set; } = "roles";

    /// <summary>The token claim with the user's stable ID, recorded in the audit log. ServiceControl's default.</summary>
    [Required]
    public string SubjectIdClaim { get; set; } = "sub";

    /// <summary>The token claim with the user's display name, recorded in the audit log. ServiceControl's default.</summary>
    [Required]
    public string SubjectNameClaim { get; set; } = "preferred_username";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enabled && RoleBasedAuthorizationEnabled)
        {
            // As in ServiceControl: roles can't be read without a token
            yield return new ValidationResult("RoleBasedAuthorizationEnabled requires authentication to be enabled.", [nameof(RoleBasedAuthorizationEnabled)]);
        }

        if (!Enabled)
        {
            yield break;
        }

        // Required in the explicit mode; with ServiceControl as the source it pins the discovered value
        if (Authority is null)
        {
            if (Source == AuthenticationSource.Explicit)
            {
                yield return new ValidationResult("The Authority is required when the authentication source is Explicit.", [nameof(Authority)]);
            }
        }
        else if (!Authority.IsAbsoluteUri)
        {
            yield return new ValidationResult("The Authority must be an absolute URL.", [nameof(Authority)]);
        }
        else if (Authority.Scheme != Uri.UriSchemeHttps && RequireHttpsMetadata)
        {
            yield return new ValidationResult("The Authority must use HTTPS. Set RequireHttpsMetadata to false for development.", [nameof(Authority)]);
        }

        if (Source == AuthenticationSource.Explicit && string.IsNullOrWhiteSpace(Audience))
        {
            yield return new ValidationResult("The Audience is required when the authentication source is Explicit.", [nameof(Audience)]);
        }
    }
}

/// <summary>The sign-in settings the UI reads from <c>GET /api/auth/configuration</c>, see docs/design.md section 5.2.</summary>
public sealed class SpaSettings : IValidatableObject
{
    /// <summary>The UI's OIDC client ID. With ServiceControl as the source, ServicePulse's by default.</summary>
    public string? ClientId { get; set; }

    /// <summary>Where the UI signs in, when it differs from <see cref="AuthenticationSettings.Authority"/>.</summary>
    public Uri? Authority { get; set; }

    /// <summary>The API scopes the UI requests: a JSON array such as <c>["api://hikyaku/api.access"]</c>.</summary>
    public string? ApiScopes { get; set; }

    /// <summary>
    /// Whether the UI requests <c>offline_access</c>, for refresh tokens. Unset means yes, or ServiceControl's choice
    /// when ServiceControl is the source.
    /// </summary>
    public bool? OfflineAccessScopeEnabled { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Authority is not null && !Authority.IsAbsoluteUri)
        {
            yield return new ValidationResult("Spa:Authority must be an absolute URL.", [nameof(Authority)]);
        }

        if (ApiScopes is not null && SignInScopes.ParseApiScopes(ApiScopes) is null)
        {
            yield return new ValidationResult("Spa:ApiScopes must be a JSON array of scopes, e.g. [\"api://hikyaku/api.access\"].", [nameof(ApiScopes)]);
        }
    }
}

public enum AuthenticationSource
{
    /// <summary>Use the identity provider settings ServiceControl publishes.</summary>
    ServiceControl,

    /// <summary>Use Hikyaku's own settings.</summary>
    Explicit,
}

/// <summary>Where the key ring that encrypts destination secrets is kept, see docs/design.md section 5.4.</summary>
public sealed class DataProtectionSettings
{
    /// <summary>
    /// A directory outside the database, e.g. a mounted volume. Defaults to <c>/keys</c> in a container and to the
    /// ASP.NET Core default location otherwise.
    /// </summary>
    public string? KeysDirectory { get; set; }
}

public sealed class DatabaseSettings
{
    [Required]
    public string ConnectionString { get; set; } = "";

    [Required]
    public string Schema { get; set; } = "hikyaku";

    [Range(1, 3600)]
    public int CommandTimeout { get; set; } = 30;
}

public sealed class OutboxSettings
{
    [Range(typeof(TimeSpan), "00:01:00", "365.00:00:00")]
    public TimeSpan DeduplicationWindow { get; set; } = TimeSpan.FromDays(7);
}

/// <summary>See docs/design.md section 5.5.</summary>
public sealed class OutboundSettings : IValidatableObject
{
    /// <summary>Allows plain HTTP destinations. For development only.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>
    /// Networks deliveries may reach even though they're private, in CIDR notation, e.g. <c>10.20.0.0/16</c>, separated
    /// by commas or semicolons, like ServiceControl's lists.
    /// </summary>
    public string? AllowedNetworks { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        SettingValues.Split(AllowedNetworks)
            .Where(network => !System.Net.IPNetwork.TryParse(network, out _))
            .Select(network => new ValidationResult($"Outbound:AllowedNetworks has '{network}', which isn't a network in CIDR notation, such as 10.20.0.0/16.", [nameof(AllowedNetworks)]));

    public OutboundOptions ToOptions() => new()
    {
        AllowHttp = AllowHttp,
        AllowedNetworks = [.. SettingValues.Split(AllowedNetworks).Select(network => System.Net.IPNetwork.Parse(network))],
    };
}

/// <summary>Settings with several values take them in one string, separated by commas or semicolons, as ServiceControl does.</summary>
static class SettingValues
{
    public static string[] Split(string? value) =>
        value?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}

[OptionsValidator]
sealed partial class HikyakuSettingsValidator : IValidateOptions<HikyakuSettings>;
