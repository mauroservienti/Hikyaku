using Hikyaku.Storage.Entities;

namespace Hikyaku.Api.Destinations;

/// <summary>
/// The body of <c>POST</c> and <c>PUT /api/destinations</c>. Secrets are write-only (docs/design.md section 5.4): on
/// update, leaving one out keeps the stored value.
/// </summary>
sealed record DestinationRequest
{
    public string? Name { get; init; }

    public DestinationType? Type { get; init; }

    public bool Enabled { get; init; } = true;

    public bool IncludeExceptionText { get; init; }

    /// <summary>Required on create. On update, null keeps the stored URL.</summary>
    public string? Url { get; init; }

    /// <summary>Webhooks only. Null keeps the stored secret, an empty string removes it.</summary>
    public string? SigningSecret { get; init; }

    /// <summary>
    /// Webhooks only. Null keeps the stored headers; otherwise this is the new set, and a null value keeps the stored
    /// value of that header.
    /// </summary>
    public Dictionary<string, string?>? Headers { get; init; }

    /// <summary>The rate limit, see docs/design.md section 3.5. Null means no limit.</summary>
    public RateLimitRequest? RateLimit { get; init; }
}

/// <summary>
/// At most <see cref="Count"/> deliveries per <see cref="Window"/>. The mode defaults to <c>Suppress</c> for Zapier and
/// <c>Throttle</c> for webhooks, and <see cref="MaxDelay"/> to 24 hours in <c>Throttle</c> mode.
/// </summary>
sealed record RateLimitRequest
{
    public int? Count { get; init; }

    public TimeSpan? Window { get; init; }

    public RateLimitMode? Mode { get; init; }

    public TimeSpan? MaxDelay { get; init; }
}
