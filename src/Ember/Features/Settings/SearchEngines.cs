namespace Ember.Features.Settings;

public sealed record SearchEngine(string Name, string Url);

public static class SearchEngines
{
    public static IReadOnlyList<SearchEngine> All { get; } =
    [
        new("Google", "https://www.google.com/search?q={0}"),
        new("DuckDuckGo", "https://duckduckgo.com/?q={0}"),
        new("Bing", "https://www.bing.com/search?q={0}"),
        new("Brave Search", "https://search.brave.com/search?q={0}"),
        new("Startpage", "https://www.startpage.com/sp/search?query={0}"),
        new("Ecosia", "https://www.ecosia.org/search?q={0}"),
    ];
}
