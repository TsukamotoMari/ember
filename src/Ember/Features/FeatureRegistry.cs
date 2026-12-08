using Ember.Core;
using Ember.Features.Sounds;
using Ember.Features.Theming;

namespace Ember.Features;

/// <summary>
/// Single entry point from the core shell into feature modules (sidebar apps, theming, sounds,
/// new tab page, AI assistant, settings). The shell calls these four methods and nothing else.
/// </summary>
public static class FeatureRegistry
{
    /// <summary>Called once after the WebView2 environment and tab manager exist, before tabs open.</summary>
    public static void Initialize(IBrowserHost host)
    {
        FeatureHosts.Add(host);
        ThemeService.Apply(host.Settings.AccentColor);
        SoundService.Initialize(host);
        NewTab.NewTabBridge.Initialize();
        Panic.PanicButton.Attach(host.Window, host);
        Downloads.DownloadNotifier.Initialize(host);
    }

    /// <summary>Extra left-rail items, shown after the built-in GX Control / History / Bookmarks.</summary>
    public static IEnumerable<SidebarItem> GetSidebarItems(IBrowserHost host)
    {
        yield return new SidebarItem("downloads", "\uE896", "Downloads", () => new Downloads.DownloadsPanel(host), 360);
        yield return new SidebarItem("ai", "", "Claude", () => new Ai.AiPanel(host), 420);

        // Sidebar apps keep you signed in, which a private window must not do.
        if (host.IsPrivate) yield break;

        foreach (var app in Sidebar.WebAppCatalog.All)
        {
            if (!host.Settings.SidebarApps.Contains(app.Id)) continue;
            yield return new SidebarItem(app.Id, app.Glyph, app.Name, () => new Sidebar.WebAppPanel(host, app), app.Width);
        }
    }

    /// <summary>Called every time a tab gets a fresh CoreWebView2 (also after the RAM limiter unloads it).</summary>
    public static void OnTabCreated(IBrowserHost host, BrowserTab tab)
    {
        SoundService.AttachTab(host, tab);
        NewTab.NewTabBridge.Attach(host, tab);
        if (tab.Core is { } page) PageScripts.Apply(page);
        if (tab.Core is { } core) Downloads.DownloadStore.Attach(host, core, tab.KeepViewAlive);
    }

    /// <param name="page">Optional page to show first, e.g. "import". Unknown values fall back to General.</param>
    public static void OpenSettings(IBrowserHost host, string? page = null) => Settings.SettingsWindow.Open(host, page);
}
