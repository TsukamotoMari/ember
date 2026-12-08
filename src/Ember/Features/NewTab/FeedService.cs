using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ember.Core;

namespace Ember.Features.NewTab;

/// <summary>One card on the new tab page. <see cref="Meta"/> is a short line under the title.</summary>
public sealed record FeedItem(string Title, string Url, string? Image, string Meta, string? Badge = null, string? Old = null, string? Date = null);

public sealed record FeedResult(IReadOnlyList<FeedItem> Items, bool Stale, bool Failed);

/// <summary>
/// Gaming news, deals and free games fetched natively (no CORS, no keys). Results are cached for 30
/// minutes in memory and on disk; when offline the last good copy is returned and marked stale.
/// </summary>
public static partial class FeedService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    /// <summary>After a failure, don't hit the network again for this long.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private static readonly (string Name, string Url)[] NewsFeeds =
    [
        ("PC Gamer", "https://www.pcgamer.com/rss/"),
        ("Rock Paper Shotgun", "https://www.rockpapershotgun.com/feed"),
        ("Eurogamer", "https://www.eurogamer.net/feed"),
    ];

    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, (DateTime At, Task<FeedResult> Task)> Cache = new();
    private static readonly object Gate = new();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EmberBrowser/0.1");
        return client;
    }

    public static Task<FeedResult> NewsAsync() => GetAsync("news", FetchNewsAsync);
    public static Task<FeedResult> DealsAsync() => GetAsync("deals", FetchDealsAsync);
    public static Task<FeedResult> FreeGamesAsync() => GetAsync("free", FetchFreeAsync);

    private static Task<FeedResult> GetAsync(string kind, Func<Task<List<FeedItem>>> fetch)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(kind, out var hit))
            {
                var bad = hit.Task.IsCompleted && (!hit.Task.IsCompletedSuccessfully || hit.Task.Result.Failed || hit.Task.Result.Stale);
                if (DateTime.UtcNow - hit.At < (bad ? RetryAfter : Lifetime)) return hit.Task;
            }
            var task = Task.Run(() => LoadAsync(kind, fetch));
            Cache[kind] = (DateTime.UtcNow, task);
            return task;
        }
    }

    private static async Task<FeedResult> LoadAsync(string kind, Func<Task<List<FeedItem>>> fetch)
    {
        var folder = Path.Combine(Paths.Root, "Cache");
        var path = Path.Combine(folder, $"feed-{kind}.json");

        // A fresh copy from a previous run avoids a request on every start.
        var disk = await ReadDiskAsync(path);
        if (disk != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < Lifetime)
            return new FeedResult(disk, Stale: false, Failed: false);

        try
        {
            var items = await fetch();
            if (items.Count > 0)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(items));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Cache is best-effort.
                }
                return new FeedResult(items, Stale: false, Failed: false);
            }
        }
        catch (Exception ex) when (IsFeedError(ex))
        {
            // Offline or the service changed: fall back to the last good copy below.
        }
        return disk != null ? new FeedResult(disk, Stale: true, Failed: false) : new FeedResult([], Stale: false, Failed: true);
    }

    private static bool IsFeedError(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or XmlException or JsonException
            or InvalidOperationException or KeyNotFoundException or IOException;

    private static async Task<List<FeedItem>?> ReadDiskAsync(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<FeedItem>>(await File.ReadAllTextAsync(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ----- News ---------------------------------------------------------------------------------

    private static async Task<List<FeedItem>> FetchNewsAsync()
    {
        var feeds = await Task.WhenAll(NewsFeeds.Select(async feed =>
        {
            try
            {
                return ParseFeed(await Http.GetStringAsync(feed.Url), feed.Name).Take(10).ToList();
            }
            catch (Exception ex) when (IsFeedError(ex))
            {
                return []; // one dead source shouldn't blank the section
            }
        }));
        return feeds.SelectMany(f => f)
            .OrderByDescending(i => i.Date, StringComparer.Ordinal)
            .Take(18)
            .ToList();
    }

    /// <summary>Handles both RSS 2.0 and Atom.</summary>
    internal static IEnumerable<FeedItem> ParseFeed(string xml, string source)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        var doc = XDocument.Load(reader);

        foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry"))
        {
            string? Text(string name) => entry.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

            var title = Text("title")?.Trim();
            var link = Text("link")?.Trim();
            if (string.IsNullOrEmpty(link))
            {
                link = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "link"
                    && (string?)e.Attribute("rel") is null or "alternate")?.Attribute("href")?.Value;
            }
            if (string.IsNullOrEmpty(title) || WebUrl(link) is not { } url) continue;

            var image = entry.Descendants()
                .Where(e => e.Name.LocalName is "content" or "thumbnail" or "enclosure")
                .Where(e => e.Attribute("url") != null
                    && ((string?)e.Attribute("type"))?.StartsWith("video", StringComparison.OrdinalIgnoreCase) != true)
                .Select(e => (string?)e.Attribute("url"))
                .FirstOrDefault();
            image ??= ImageTag().Match(Text("encoded") ?? Text("description") ?? Text("content") ?? "") is { Success: true } m
                ? WebUtility.HtmlDecode(m.Groups[1].Value)
                : null;

            var date = Text("pubDate") ?? Text("published") ?? Text("updated") ?? Text("date");
            var iso = DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
                ? d.UtcDateTime.ToString("o", CultureInfo.InvariantCulture)
                : "";

            yield return new FeedItem(WebUtility.HtmlDecode(title), url, WebUrl(image), source, Date: iso);
        }
    }

    [GeneratedRegex("""<img[^>]+src=["']([^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex ImageTag();

    // ----- Deals (CheapShark) -------------------------------------------------------------------

    private static async Task<List<FeedItem>> FetchDealsAsync()
    {
        const string url = "https://www.cheapshark.com/api/1.0/deals?storeID=1&upperPrice=40&pageSize=24&sortBy=Deal%20Rating&onSale=1";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var items = new List<FeedItem>();
        foreach (var deal in doc.RootElement.EnumerateArray())
        {
            var title = Str(deal, "title");
            var id = Str(deal, "dealID");
            if (title == null || id == null) continue;
            double.TryParse(Str(deal, "savings"), CultureInfo.InvariantCulture, out var savings);
            items.Add(new FeedItem(
                title,
                "https://www.cheapshark.com/redirect?dealID=" + id, // dealID arrives already URL-encoded
                WebUrl(Str(deal, "thumb")),
                "$" + Str(deal, "salePrice"),
                Badge: savings >= 1 ? $"-{savings:0}%" : null,
                Old: "$" + Str(deal, "normalPrice")));
        }
        return items.DistinctBy(i => i.Title).Take(12).ToList();
    }

    // ----- Free games (GamerPower) --------------------------------------------------------------

    private static async Task<List<FeedItem>> FetchFreeAsync()
    {
        const string url = "https://www.gamerpower.com/api/giveaways?platform=pc&type=game&sort-by=date";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        // With no active giveaways the API returns an object instead of an array.
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        var items = new List<FeedItem>();
        foreach (var game in doc.RootElement.EnumerateArray())
        {
            var title = Str(game, "title");
            if (title == null || WebUrl(Str(game, "open_giveaway_url")) is not { } link) continue;
            var worth = Str(game, "worth");
            var meta = Str(game, "platforms") ?? "PC";
            if (DateTime.TryParse(Str(game, "end_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                meta = $"Ends {end.ToString("MMM d", CultureInfo.InvariantCulture)} · {meta}";
            items.Add(new FeedItem(title, link, WebUrl(Str(game, "thumbnail")), meta, Badge: "FREE",
                Old: worth is null or "N/A" ? null : worth));
            if (items.Count == 12) break;
        }
        return items;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? WebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
}
