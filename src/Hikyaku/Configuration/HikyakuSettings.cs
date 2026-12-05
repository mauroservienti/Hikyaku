using System.ComponentModel.DataAnnotations;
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
}

public enum DatabaseEngine
{
    SQLServer,
    PostgreSQL,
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

[OptionsValidator]
sealed partial class HikyakuSettingsValidator : IValidateOptions<HikyakuSettings>;
