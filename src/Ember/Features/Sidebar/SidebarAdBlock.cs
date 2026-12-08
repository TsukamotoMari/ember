using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Sidebar;

/// <summary>
/// The ad blocker for sidebar web apps: same rules, switch and session counter as tabs.
/// Call before the first navigation.
/// </summary>
internal static class SidebarAdBlock
{
    public static void Attach(IBrowserHost host, CoreWebView2 core, string appUrl) =>
        // Before the first navigation commits the page is about:blank; judge against the app's own site.
        host.AdBlocker.Attach(core, host.WebEnvironment, () => WebHost(core.Source) != null ? core.Source : appUrl);

    private static string? WebHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : null;
}
