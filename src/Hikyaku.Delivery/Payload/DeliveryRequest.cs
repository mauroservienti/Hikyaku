using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Hikyaku.Delivery.Payload;

/// <summary>Where and how to send one delivery, with secrets already decrypted.</summary>
public sealed record DeliveryTarget(Uri Url, string? SigningSecret, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// Builds the outbound request, see docs/design.md section 5.9. Every request carries the notification ID as
/// <c>Idempotency-Key</c>, which stays the same across retries. With a signing secret it also carries
/// <c>X-Hikyaku-Timestamp</c> and <c>X-Hikyaku-Signature: v1=hex(HMAC-SHA256(secret, timestamp + "." + body))</c>.
/// </summary>
public static class DeliveryRequest
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string TimestampHeader = "X-Hikyaku-Timestamp";
    public const string SignatureHeader = "X-Hikyaku-Signature";

    /// <summary>Headers a destination's static headers may not set.</summary>
    public static readonly IReadOnlySet<string> ReservedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Type", "Content-Length", "Transfer-Encoding", "Connection", "User-Agent",
        IdempotencyKeyHeader, TimestampHeader, SignatureHeader,
    };

    static readonly ProductInfoHeaderValue UserAgent = new("Hikyaku", "1.0");

    public static HttpRequestMessage Create(DeliveryTarget target, Guid notificationId, byte[] body, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(body);

        var request = new HttpRequestMessage(HttpMethod.Post, target.Url)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.UserAgent.Add(UserAgent);
        request.Headers.Add(IdempotencyKeyHeader, notificationId.ToString());

        foreach (var (name, value) in target.Headers)
        {
            if (ReservedHeaders.Contains(name))
            {
                request.Dispose();
                throw new InvalidDestinationException($"The destination's static headers may not set '{name}'.");
            }

            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (!string.IsNullOrEmpty(target.SigningSecret))
        {
            var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            request.Headers.Add(TimestampHeader, timestamp);
            request.Headers.Add(SignatureHeader, $"v1={Sign(target.SigningSecret, timestamp, body)}");
        }

        return request;
    }

    public static string Sign(string secret, string timestamp, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(timestamp);
        ArgumentNullException.ThrowIfNull(body);

        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed, prefix.Length);

        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    }
}
