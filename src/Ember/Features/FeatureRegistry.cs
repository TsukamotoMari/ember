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
        ThemeService.Apply(host.Settings.AccentColor);
        SoundService.Initialize(host);
        NewTab.NewTabBridge.Initialize(host);
    }

    /// <summary>Extra left-rail items, shown after the built-in GX Control / History / Bookmarks.</summary>
    public static IEnumerable<SidebarItem> GetSidebarItems(IBrowserHost host)
    {
        yield return new SidebarItem("ai", "", "Claude", () => new Ai.AiPanel(host), 420);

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
    }

    /// <param name="page">Optional page to show first, e.g. "import". Unknown values fall back to General.</param>
    public static void OpenSettings(IBrowserHost host, string? page = null) => Settings.SettingsWindow.Open(host, page);
}
