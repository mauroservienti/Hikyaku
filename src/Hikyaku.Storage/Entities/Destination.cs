namespace Hikyaku.Storage.Entities;

/// <summary>
/// A place notifications are delivered to, see docs/design.md section 6.1.
/// Secret values are stored encrypted, see section 5.4.
/// </summary>
public sealed class Destination
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public DestinationType Type { get; set; }

    public bool Enabled { get; set; }

    public bool IncludeExceptionText { get; set; }

    public int PayloadSchemaVersion { get; set; } = 1;

    public required string EncryptedUrl { get; set; }

    public string? EncryptedSigningSecret { get; set; }

    public string? EncryptedHeaders { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<Rule> Rules { get; } = [];
}

/// <remarks>Stored by name: values can be reordered or added, but not renamed.</remarks>
public enum DestinationType
{
    Zapier,
    Webhook,
}
