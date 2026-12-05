using System.ComponentModel.DataAnnotations;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Storage;
using Microsoft.Extensions.Options;

namespace Hikyaku.Configuration;

/// <summary>
/// Settings bound from the <c>Hikyaku</c> configuration section, see docs/design.md sections 4.2 and 4.7.
/// </summary>
public sealed class HikyakuSettings
{
    public const string SectionName = "Hikyaku";

    [Required]
    public string TransportType { get; set; } = "";

    public string? ConnectionString { get; set; }

    public bool IncludeLearningTransport { get; set; }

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

    /// <summary>CIDR networks deliveries may reach even though they're private, e.g. <c>10.20.0.0/16</c>.</summary>
    public List<string> AllowedNetworks { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        AllowedNetworks
            .Where(network => !System.Net.IPNetwork.TryParse(network, out _))
            .Select(network => new ValidationResult($"'{network}' is not a CIDR network, e.g. 10.20.0.0/16.", [nameof(AllowedNetworks)]));

    public OutboundOptions ToOptions() => new()
    {
        AllowHttp = AllowHttp,
        AllowedNetworks = [.. AllowedNetworks.Select(network => System.Net.IPNetwork.Parse(network))],
    };
}

[OptionsValidator]
sealed partial class HikyakuSettingsValidator : IValidateOptions<HikyakuSettings>;
