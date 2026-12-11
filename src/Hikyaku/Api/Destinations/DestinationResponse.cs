using System.Security.Cryptography;
using Hikyaku.Delivery;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Api.Destinations;

/// <summary>
/// A destination as the API shows it: secrets are masked, never returned, see docs/design.md section 5.4.
/// </summary>
/// <param name="Url">The masked URL, or null when the key ring can't decrypt it.</param>
/// <param name="Headers">Static header names, each with a masked value.</param>
sealed record DestinationResponse(
    Guid Id,
    string Name,
    DestinationType Type,
    bool Enabled,
    bool IncludeExceptionText,
    int PayloadSchemaVersion,
    string? Url,
    bool HasSigningSecret,
    IReadOnlyDictionary<string, string> Headers,
    bool SecretsReadable,
    RateLimit? RateLimit,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static DestinationResponse From(Destination destination, DestinationSecrets secrets)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(secrets);

        string? url = null;
        IReadOnlyDictionary<string, string> headers = new Dictionary<string, string>();
        var readable = true;
        try
        {
            url = Uri.TryCreate(secrets.Unprotect(destination.EncryptedUrl), UriKind.Absolute, out var parsed) ? SecretMask.Url(parsed) : SecretMask.Mask;
            headers = secrets.UnprotectHeaders(destination.EncryptedHeaders).Keys.ToDictionary(name => name, _ => SecretMask.Mask, StringComparer.OrdinalIgnoreCase);
        }
        catch (CryptographicException)
        {
            // The key ring doesn't hold the key these secrets were encrypted with (section 5.4)
            readable = false;
        }

        return new DestinationResponse(
            destination.Id,
            destination.Name,
            destination.Type,
            destination.Enabled,
            destination.IncludeExceptionText,
            destination.PayloadSchemaVersion,
            url,
            destination.EncryptedSigningSecret is not null,
            headers,
            readable,
            destination.RateLimit,
            destination.CreatedAt,
            destination.UpdatedAt);
    }
}
