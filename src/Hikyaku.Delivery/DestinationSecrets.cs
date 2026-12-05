using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Hikyaku.Delivery;

/// <summary>
/// Encrypts destination secrets (URL, signing secret, header values) before they're stored, see docs/design.md
/// section 5.4. The key ring is kept outside the database, so a database backup alone can't decrypt them.
/// </summary>
public sealed class DestinationSecrets(IDataProtectionProvider provider)
{
    readonly IDataProtector protector = provider.CreateProtector("Hikyaku.Destinations.v1");

    public string Protect(string plaintext) => protector.Protect(plaintext);

    public string Unprotect(string ciphertext) => protector.Unprotect(ciphertext);

    public string ProtectHeaders(IReadOnlyDictionary<string, string> headers) => protector.Protect(JsonSerializer.Serialize(headers));

    public IReadOnlyDictionary<string, string> UnprotectHeaders(string? ciphertext) => string.IsNullOrEmpty(ciphertext)
        ? new Dictionary<string, string>()
        : JsonSerializer.Deserialize<Dictionary<string, string>>(protector.Unprotect(ciphertext)) ?? [];
}
