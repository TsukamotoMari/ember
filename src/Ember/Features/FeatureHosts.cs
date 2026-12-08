using Ember.Core;

namespace Ember.Features;

/// <summary>
/// The open browser windows. FeatureRegistry.Initialize runs once per window, so anything that must
/// reach "every window" (theme repaint, new tab refresh, panic button) goes through this list.
/// All access is on the UI thread.
/// </summary>
internal static class FeatureHosts
{
    private static readonly List<IBrowserHost> Hosts = [];

    public static IReadOnlyList<IBrowserHost> All => Hosts;

    public static void Add(IBrowserHost host)
    {
        if (Hosts.Contains(host)) return;
        Hosts.Add(host);
        host.Window.Closed += (_, _) => Hosts.Remove(host);
    }

    public static void RefreshChrome()
    {
        foreach (var host in Hosts) host.RefreshChrome();
    }

    public static void RefreshSidebars()
    {
        foreach (var host in Hosts) host.RefreshSidebar();
    }

    public static IEnumerable<(IBrowserHost Host, BrowserTab Tab)> Tabs =>
        Hosts.SelectMany(h => h.Tabs.Tabs.Select(t => (h, t)));
}
