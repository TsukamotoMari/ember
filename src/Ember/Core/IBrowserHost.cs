using System.Windows;
using Ember.Services;
using Microsoft.Web.WebView2.Core;

namespace Ember.Core;

/// <summary>The surface features use to talk to the browser. Implemented by MainWindow.</summary>
public interface IBrowserHost
{
    Window Window { get; }

    /// <summary>
    /// True for private windows: their tabs keep no cookies, cache or history after the window closes.
    /// Features must not persist anything they learn in a private window (downloads list, history,
    /// recent items). Each window has its own host; FeatureRegistry.Initialize runs once per window.
    /// </summary>
    bool IsPrivate { get; }
    CoreWebView2Environment WebEnvironment { get; }
    EmberSettings Settings { get; }
    TabManager Tabs { get; }
    HistoryService History { get; }
    BookmarkService Bookmarks { get; }
    AdBlocker AdBlocker { get; }

    /// <summary>Open a URL (or the new tab page when null) in a new tab.</summary>
    Task<BrowserTab> OpenTabAsync(string? url, bool activate = true);

    /// <summary>Navigate the active tab; accepts URLs or search text like the address bar.</summary>
    void NavigateActive(string input);

    /// <summary>Toggle a sidebar panel by its <see cref="SidebarItem.Id"/>.</summary>
    void ToggleSidePanel(string id);

    /// <summary>Re-query FeatureRegistry.GetSidebarItems and rebuild the feature rail buttons.
    /// Panels for surviving ids are kept; removed panels are closed and disposed if IDisposable.</summary>
    void RefreshSidebar();

    /// <summary>
    /// Decorate a rail button: <paramref name="badge"/> is 1-3 chars in an accent pill (null = none), <paramref name="progress"/>
    /// draws a thin bar, 0..1 (null = none). Survives RefreshSidebar; may be set before the item exists. Any thread.
    /// </summary>
    void SetRailBadge(string id, string? badge, double? progress);

    /// <summary>Repaint toolbar state (shield, star, security icon) after settings/theme changes.</summary>
    void RefreshChrome();
}

/// <summary>An icon on the left rail that opens a side panel.</summary>
/// <param name="Glyph">A Segoe Fluent Icons / MDL2 glyph, e.g. "".</param>
/// <param name="CreatePanel">Called once, lazily; the panel is cached afterwards.</param>
public sealed record SidebarItem(string Id, string Glyph, string Tooltip, Func<FrameworkElement> CreatePanel, double PanelWidth = 380);

/// <summary>Optional: side panels implementing this are told when they are shown/hidden (e.g. to suspend a WebView).</summary>
public interface ISidePanelLifecycle
{
    void OnShown();
    void OnHidden();
}
