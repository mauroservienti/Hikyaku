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

    /// <summary>The destination's rate limit, see docs/design.md section 3.5, or null for no limit.</summary>
    public RateLimit? RateLimit { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<Rule> Rules { get; } = [];
}

/// <summary>
/// At most <paramref name="Count"/> deliveries per <paramref name="Window"/>, see docs/design.md section 3.5.
/// </summary>
/// <param name="MaxDelay"><see cref="RateLimitMode.Throttle"/> only: how long a delivery may wait for its slot.</param>
public sealed record RateLimit(int Count, TimeSpan Window, RateLimitMode Mode, TimeSpan? MaxDelay);

/// <summary>What happens to a delivery over the limit, see docs/design.md section 3.5.</summary>
/// <remarks>
/// Stored by name, so values can't be renamed. The values are explicit because they also travel as numbers in queued
/// messages: never change one.
/// </remarks>
public enum RateLimitMode
{
    /// <summary>Recorded as suppressed and not sent; the next delivery carries the count.</summary>
    Suppress = 0,

    /// <summary>Deferred until the limit allows.</summary>
    Throttle = 1,
}

/// <remarks>Stored by name: values can be reordered or added, but not renamed.</remarks>
public enum DestinationType
{
    Zapier,
    Webhook,
}
