namespace Ember.Core;

/// <summary>Turns address-bar text into a URL: explicit URLs, bare domains, or a web search.</summary>
public static class AddressInput
{
    private static readonly HashSet<string> AllowedSchemes =
        ["http", "https", "file", "about", "edge", "view-source", "data"];

    /// <param name="searchUrl">Search template with "{0}" for the escaped query.</param>
    /// <returns>Null for blank input.</returns>
    public static string? Resolve(string input, string searchUrl)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;

        // "javascript:" and unknown schemes fall through to search on purpose.
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && AllowedSchemes.Contains(uri.Scheme))
            return uri.AbsoluteUri;

        if (!text.Contains(' '))
        {
            var isLocal = text.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
                       || text.StartsWith("127.0.0.1");
            var candidate = (isLocal ? "http://" : "https://") + text;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var guessed)
                && (isLocal || (guessed.Host.Contains('.') && !guessed.Host.EndsWith('.'))))
                return guessed.AbsoluteUri;
        }
        return string.Format(searchUrl, Uri.EscapeDataString(text));
    }
}
