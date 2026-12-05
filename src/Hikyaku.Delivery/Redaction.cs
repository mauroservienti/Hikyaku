using System.Text.RegularExpressions;

namespace Hikyaku.Delivery;

/// <summary>
/// Removes URLs, which can be destination secrets, from text that's stored or shown, see docs/design.md section 5.4.
/// </summary>
public static partial class Redaction
{
    public const int MaximumLength = 2000;

    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var redacted = Url().Replace(text, "[redacted URL]");
        return redacted.Length <= MaximumLength ? redacted : redacted[..MaximumLength] + "…";
    }

    // Trailing punctuation is left alone, so "(see https://x/y)." keeps its ")."
    [GeneratedRegex(@"\b[a-z][a-z0-9+.\-]*://[^\s'""<>]*[^\s'""<>).,;:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();
}
