using System.Runtime.InteropServices;
using System.Text.Json;
using Ember.Core;
using Ember.Features.Theming;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.NewTab;

/// <summary>
/// Native side of the new tab page. Messages are only accepted from https://ember.newtab/, and data
/// (which includes history) is only posted while the tab is still showing that page.
/// </summary>
public static class NewTabBridge
{
    private const string Origin = "https://" + BrowserTab.NewTabHost + "/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static bool _subscribed;

    public static void Initialize()
    {
        if (_subscribed) return; // once for all windows
        _subscribed = true;
        ThemeService.Changed += (_, _) => Refresh();
        WallpaperStore.Changed += (_, _) => Refresh();
    }

    public static void Attach(IBrowserHost host, BrowserTab tab)
    {
        if (tab.Core is not { } core) return;
        core.SetVirtualHostNameToFolderMapping(WallpaperStore.VirtualHost, WallpaperStore.Folder,
            CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += (_, e) =>
        {
            if (!e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
            OnMessage(host, tab, core, e.WebMessageAsJson);
        };
    }

    /// <summary>Re-send look and speed dial to every open new tab page (after a settings change).</summary>
    public static void Refresh()
    {
        foreach (var (host, tab) in FeatureHosts.Tabs.ToList())
        {
            if (tab.Core is not { } core || !tab.IsNewTabPage) continue;
            SendPage(host, core);
            SendFeeds(host, core); // cached, and fills a section that was just switched on
        }
    }

    private static void OnMessage(IBrowserHost host, BrowserTab tab, CoreWebView2 core, string json)
    {
        string? type, value;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            type = doc.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            value = doc.RootElement.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException)
        {
            return;
        }

        switch (type)
        {
            case "ready":
                SendPage(host, core);
                SendFeeds(host, core);
                break;
            case "search" when !string.IsNullOrWhiteSpace(value) && tab == host.Tabs.Active:
                host.NavigateActive(value);
                break;
            case "open" when IsWebUrl(value):
                core.Navigate(value!);
                break;
            case "openTab" when IsWebUrl(value):
                _ = host.OpenTabAsync(value, activate: false);
                break;
            case "settings":
                // Don't open a modal-ish window from inside a WebView2 event handler.
                host.Window.Dispatcher.BeginInvoke(() => FeatureRegistry.OpenSettings(host));
                break;
        }
    }

    private static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static void SendPage(IBrowserHost host, CoreWebView2 core)
    {
        var s = host.Settings;
        Post(core, new
        {
            type = "page",
            accent = ThemeService.CurrentHex,
            wallpaper = WallpaperStore.UrlFor(s),
            wallpaperIsVideo = WallpaperStore.IsVideo(s.WallpaperFile),
            dim = Math.Clamp(s.WallpaperDimPercent, 0, 90) / 100.0,
            searchName = SearchName(s.SearchUrl),
            show = new { dial = s.NewTabShowSpeedDial, news = s.NewTabShowNews, deals = s.NewTabShowDeals, free = s.NewTabShowFreeGames },
            dials = s.NewTabShowSpeedDial ? SpeedDial(host) : [],
        });
    }

    private static void SendFeeds(IBrowserHost host, CoreWebView2 core)
    {
        // Disabled sections make no network requests.
        if (host.Settings.NewTabShowNews) _ = SendFeedAsync(core, "news", FeedService.NewsAsync());
        if (host.Settings.NewTabShowDeals) _ = SendFeedAsync(core, "deals", FeedService.DealsAsync());
        if (host.Settings.NewTabShowFreeGames) _ = SendFeedAsync(core, "free", FeedService.FreeGamesAsync());
    }

    private static async Task SendFeedAsync(CoreWebView2 core, string kind, Task<FeedResult> pending)
    {
        var result = await pending; // resumes on the UI thread, as CoreWebView2 requires
        Post(core, new { type = "feed", kind, items = result.Items, stale = result.Stale, failed = result.Failed });
    }

    private static void Post(CoreWebView2 core, object message)
    {
        try
        {
            if (!core.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or COMException)
        {
            // The tab was closed or unloaded while we were fetching.
        }
    }

    private sealed record Dial(string Title, string Url, bool Pinned);

    /// <summary>
    /// Your own bookmarks first, then the most visited sites from history, one per site. Imported
    /// bookmarks (they have a folder) can number thousands, so they only fill a few leftover slots.
    /// </summary>
    private static List<Dial> SpeedDial(IBrowserHost host)
    {
        const int max = 16, maxOwnBookmarks = 12, maxImported = 4;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dials = new List<Dial>();

        void AddBookmarks(IEnumerable<Services.Bookmark> bookmarks, int limit, bool onePerHost)
        {
            foreach (var b in bookmarks)
            {
                if (limit <= 0 || dials.Count >= max) return;
                if (WebUri(b.Url) is not { } uri) continue;
                // Your own bookmarks all show, even several from one site.
                if (!seen.Add(uri.Host) && onePerHost) continue;
                dials.Add(new Dial(b.Title, b.Url, true));
                limit--;
            }
        }

        AddBookmarks(host.Bookmarks.Items.Where(b => b.Folder.Length == 0), maxOwnBookmarks, onePerHost: false);

        var visited = host.History.Entries
            .Select(e => (Entry: e, Uri: WebUri(e.Url)))
            .Where(x => x.Uri != null)
            .GroupBy(x => x.Uri!.Host, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Host = g.Key,
                Visits = g.Sum(x => x.Entry.VisitCount),
                // Prefer the site's front page when it was visited, else the most used page.
                Top = g.OrderByDescending(x => x.Uri!.AbsolutePath == "/").ThenByDescending(x => x.Entry.VisitCount).First().Entry,
            })
            .OrderByDescending(g => g.Visits);

        foreach (var site in visited)
        {
            if (dials.Count >= max) break;
            if (!seen.Add(site.Host)) continue;
            var name = site.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? site.Host[4..] : site.Host;
            dials.Add(new Dial(name, site.Top.Url, false));
        }

        AddBookmarks(host.Bookmarks.Items.Where(b => b.Folder.Length > 0).OrderByDescending(b => b.AddedUtc), maxImported, onePerHost: true);
        return dials;
    }

    private static Uri? WebUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    private static string SearchName(string searchUrl) =>
        Settings.SearchEngines.All.FirstOrDefault(e => e.Url == searchUrl)?.Name ?? "the web";
}
