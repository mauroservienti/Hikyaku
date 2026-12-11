using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hikyaku.Delivery;
using Hikyaku.Delivery.Outbound;
using Hikyaku.Delivery.Payload;
using Hikyaku.Storage.Entities;

namespace Hikyaku.Api.Destinations;

/// <summary>
/// Validates a <see cref="DestinationRequest"/> and applies it to a destination, encrypting new secrets. Kept secrets
/// stay as stored ciphertext; they're decrypted only to tell whether a value changed or to check the URL.
/// </summary>
sealed partial class DestinationEditor(DestinationSecrets secrets, OutboundOptions outbound)
{
    public const int MaximumNameLength = 200;

    public const int MaximumRateLimitCount = 10_000;

    public static readonly TimeSpan MinimumRateLimitWindow = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MaximumRateLimitWindow = TimeSpan.FromDays(1);

    public static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromHours(24);

    public static readonly TimeSpan MaximumMaxDelay = TimeSpan.FromDays(7);

    /// <returns>Validation errors by field, or null when the request was applied.</returns>
    /// <param name="changedFields">The changed fields, named as in the API, for the audit log.</param>
    public Dictionary<string, string[]>? Apply(DestinationRequest request, Destination destination, bool creating, out List<string> changedFields)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);

        var errors = new Dictionary<string, List<string>>();
        void Error(string field, string message) => (errors.TryGetValue(field, out var list) ? list : errors[field] = []).Add(message);

        changedFields = [];

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Error(nameof(request.Name), "A name is required.");
        }
        else if (name.Length > MaximumNameLength)
        {
            Error(nameof(request.Name), $"The name can't be longer than {MaximumNameLength} characters.");
        }

        if (request.Type is not { } type || !Enum.IsDefined(type))
        {
            Error(nameof(request.Type), $"The type must be one of: {string.Join(", ", Enum.GetNames<DestinationType>())}.");
            return Errors(errors);
        }

        var zapier = type == DestinationType.Zapier;
        var url = Url(request, destination, creating, Error);
        if (url is not null && OutboundHttp.Validate(url, zapier, outbound) is { } urlError)
        {
            Error(nameof(request.Url), urlError);
        }

        if (zapier && !string.IsNullOrEmpty(request.SigningSecret))
        {
            Error(nameof(request.SigningSecret), "Zapier destinations can't have a signing secret.");
        }

        if (zapier && request.Headers is { Count: > 0 })
        {
            Error(nameof(request.Headers), "Zapier destinations can't have static headers.");
        }

        var headers = zapier ? null : Headers(request, destination, creating, Error);
        var rateLimit = RateLimit(request.RateLimit, type, Error);

        if (errors.Count > 0)
        {
            return Errors(errors);
        }

        Set(changedFields, nameof(Destination.Name), creating || destination.Name != name, () => destination.Name = name!);
        Set(changedFields, nameof(Destination.Type), creating || destination.Type != type, () => destination.Type = type);
        Set(changedFields, nameof(Destination.Enabled), creating || destination.Enabled != request.Enabled, () => destination.Enabled = request.Enabled);
        Set(changedFields, nameof(Destination.IncludeExceptionText), creating || destination.IncludeExceptionText != request.IncludeExceptionText, () => destination.IncludeExceptionText = request.IncludeExceptionText);
        Set(changedFields, nameof(Destination.RateLimit), destination.RateLimit != rateLimit, () => destination.RateLimit = rateLimit);

        if (request.Url is not null)
        {
            Set(changedFields, nameof(request.Url), creating || TryUnprotect(destination.EncryptedUrl) != url!.AbsoluteUri, () => destination.EncryptedUrl = secrets.Protect(url!.AbsoluteUri));
        }

        // A Zapier destination keeps no webhook settings, so switching to Zapier removes them
        if (zapier || request.SigningSecret == "")
        {
            Set(changedFields, nameof(request.SigningSecret), destination.EncryptedSigningSecret is not null, () => destination.EncryptedSigningSecret = null);
        }
        else if (request.SigningSecret is { } signingSecret)
        {
            var changed = destination.EncryptedSigningSecret is null || TryUnprotect(destination.EncryptedSigningSecret) != signingSecret;
            Set(changedFields, nameof(request.SigningSecret), changed, () => destination.EncryptedSigningSecret = secrets.Protect(signingSecret));
        }

        if (zapier)
        {
            Set(changedFields, nameof(request.Headers), destination.EncryptedHeaders is not null, () => destination.EncryptedHeaders = null);
        }
        else if (headers is not null)
        {
            var current = destination.EncryptedHeaders is null ? new Dictionary<string, string>() : TryUnprotectHeaders(destination.EncryptedHeaders);
            var changed = current is null || current.Count != headers.Count || headers.Any(header => !current.TryGetValue(header.Key, out var value) || value != header.Value);
            Set(changedFields, nameof(request.Headers), changed, () => destination.EncryptedHeaders = headers.Count == 0 ? null : secrets.ProtectHeaders(headers));
        }

        return null;
    }

    /// <summary>Fills in the defaults of docs/design.md section 3.5, so the stored limit is complete.</summary>
    static RateLimit? RateLimit(RateLimitRequest? request, DestinationType type, Action<string, string> error)
    {
        if (request is null)
        {
            return null;
        }

        const string field = nameof(DestinationRequest.RateLimit);
        var valid = true;
        void Invalid(string message)
        {
            error(field, message);
            valid = false;
        }

        if (request.Count is not (>= 1 and <= MaximumRateLimitCount))
        {
            Invalid($"The count must be between 1 and {MaximumRateLimitCount}.");
        }

        if (request.Window is not { } window || window < MinimumRateLimitWindow || window > MaximumRateLimitWindow || window.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            Invalid("The window must be a whole number of seconds, from 1 second to 1 day.");
        }

        var mode = request.Mode ?? (type == DestinationType.Zapier ? RateLimitMode.Suppress : RateLimitMode.Throttle);
        if (!Enum.IsDefined(mode))
        {
            Invalid($"The mode must be one of: {string.Join(", ", Enum.GetNames<RateLimitMode>())}.");
        }

        TimeSpan? maxDelay = null;
        if (mode == RateLimitMode.Throttle)
        {
            maxDelay = request.MaxDelay ?? DefaultMaxDelay;
            if (maxDelay <= TimeSpan.Zero || maxDelay > MaximumMaxDelay || maxDelay.Value.Ticks % TimeSpan.TicksPerSecond != 0)
            {
                Invalid("The maximum delay must be a whole number of seconds, up to 7 days.");
            }
        }
        else if (request.MaxDelay is not null)
        {
            Invalid("The maximum delay applies to the Throttle mode only.");
        }

        return valid ? new RateLimit(request.Count!.Value, request.Window!.Value, mode, maxDelay) : null;
    }

    Uri? Url(DestinationRequest request, Destination destination, bool creating, Action<string, string> error)
    {
        if (request.Url is not null)
        {
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url))
            {
                error(nameof(request.Url), "The URL must be absolute.");
                return null;
            }

            return url;
        }

        if (creating)
        {
            error(nameof(request.Url), "A URL is required.");
            return null;
        }

        // The stored URL still has to suit the type, which may have changed
        if (TryUnprotect(destination.EncryptedUrl) is not { } stored || !Uri.TryCreate(stored, UriKind.Absolute, out var storedUrl))
        {
            error(nameof(request.Url), "The stored URL can't be decrypted. Send a new one.");
            return null;
        }

        return storedUrl;
    }

    Dictionary<string, string>? Headers(DestinationRequest request, Destination destination, bool creating, Action<string, string> error)
    {
        if (request.Headers is null)
        {
            return null;
        }

        IReadOnlyDictionary<string, string>? stored = null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in request.Headers)
        {
            if (!HeaderName().IsMatch(name))
            {
                error(nameof(request.Headers), $"'{name}' isn't a valid header name.");
                continue;
            }

            if (DeliveryRequest.ReservedHeaders.Contains(name))
            {
                error(nameof(request.Headers), $"'{name}' is set by Hikyaku and can't be a static header.");
                continue;
            }

            if (!headers.TryAdd(name, value ?? ""))
            {
                error(nameof(request.Headers), $"'{name}' is listed more than once.");
                continue;
            }

            if (value is null)
            {
                stored ??= creating || destination.EncryptedHeaders is null ? new Dictionary<string, string>() : TryUnprotectHeaders(destination.EncryptedHeaders);
                if (stored is null)
                {
                    error(nameof(request.Headers), "The stored headers can't be decrypted. Send every value again.");
                    return null;
                }

                if (!stored.TryGetValue(name, out var kept))
                {
                    error(nameof(request.Headers), $"'{name}' has no stored value to keep. Send its value.");
                    continue;
                }

                headers[name] = kept;
            }
            else if (value.AsSpan().ContainsAny('\r', '\n'))
            {
                error(nameof(request.Headers), $"The value of '{name}' can't contain line breaks.");
            }
        }

        return headers;
    }

    string? TryUnprotect(string ciphertext)
    {
        try
        {
            return secrets.Unprotect(ciphertext);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    IReadOnlyDictionary<string, string>? TryUnprotectHeaders(string ciphertext)
    {
        try
        {
            return secrets.UnprotectHeaders(ciphertext);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    static void Set(List<string> changedFields, string field, bool changed, Action apply)
    {
        if (changed)
        {
            apply();
            changedFields.Add(JsonNamingPolicy.CamelCase.ConvertName(field));
        }
    }

    static Dictionary<string, string[]> Errors(Dictionary<string, List<string>> errors) =>
        errors.ToDictionary(error => JsonNamingPolicy.CamelCase.ConvertName(error.Key), error => error.Value.ToArray());

    // RFC 9110 token characters
    [GeneratedRegex(@"^[!#$%&'*+.^_`|~0-9A-Za-z\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderName();
}
