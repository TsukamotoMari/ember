using System.Globalization;
using System.Text.RegularExpressions;

namespace Ember.Features.Mods;

/// <summary>
/// Which sites a mod applies to. "example.com" covers the domain and its subdomains, "*.example.com" only
/// subdomains, and "*" (or no pattern) every site.
/// </summary>
internal static partial class HostPattern
{
    [GeneratedRegex(@"^(\*\.)?[a-z0-9_]([a-z0-9_-]*[a-z0-9_])?(\.[a-z0-9_]([a-z0-9_-]*[a-z0-9_])?)*$")]
    private static partial Regex Valid();

    /// <summary>Accepts what people paste (URLs, "www.", ports). Null when it isn't a host.</summary>
    public static string? Normalize(string input)
    {
        var text = input.Trim().ToLowerInvariant();
        if (text == "*") return "*";
        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) text = text[(scheme + 3)..];
        var end = text.IndexOfAny(['/', '?', '#']);
        if (end >= 0) text = text[..end];
        var port = text.LastIndexOf(':');
        if (port >= 0 && text[(port + 1)..].All(char.IsAsciiDigit)) text = text[..port];
        text = text.TrimEnd('.');
        if (text.StartsWith("www.", StringComparison.Ordinal)) text = text[4..];

        var wildcard = text.StartsWith("*.", StringComparison.Ordinal);
        var host = wildcard ? text[2..] : text;
        if (host.Any(c => c > 127))
        {
            try
            {
                host = new IdnMapping().GetAscii(host); // pages report punycode
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        text = wildcard ? "*." + host : host;
        return Valid().IsMatch(text) ? text : null;
    }

    /// <summary>Splits a comma, space or line separated list; anything unreadable is returned in <paramref name="rejected"/>.</summary>
    public static List<string> ParseList(string text, out List<string> rejected)
    {
        var good = new List<string>();
        rejected = [];
        foreach (var part in text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Normalize(part) is not { } pattern) rejected.Add(part);
            else if (!good.Contains(pattern)) good.Add(pattern);
        }
        return good;
    }

    /// <summary>A regular expression over the host name. The injected script uses this exact expression.</summary>
    public static string ToRegex(IReadOnlyCollection<string> patterns)
    {
        if (patterns.Count == 0 || patterns.Contains("*")) return "";
        var parts = patterns.Select(p => p.StartsWith("*.", StringComparison.Ordinal)
            ? @".+\." + Regex.Escape(p[2..])
            : @"(?:.+\.)?" + Regex.Escape(p));
        return "^(?:" + string.Join('|', parts) + ")$";
    }

    public static bool Matches(string host, IReadOnlyCollection<string> patterns) =>
        Regex.IsMatch(host, ToRegex(patterns), RegexOptions.IgnoreCase);
}
