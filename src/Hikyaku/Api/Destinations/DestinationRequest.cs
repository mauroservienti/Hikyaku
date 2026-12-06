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
}
