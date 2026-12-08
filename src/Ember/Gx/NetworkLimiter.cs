using System.Globalization;
using Ember.Core;

namespace Ember.Gx;

/// <summary>
/// Bandwidth limiter built on Chromium's DevTools network emulation. WebView2 has no global throttle,
/// so the total budget is split evenly across awake tabs and re-split when tabs open, close or sleep.
/// Approximation: out-of-process iframes and service workers aren't covered by the page's emulation.
/// </summary>
public sealed class NetworkLimiter
{
    public async Task ApplyAsync(IEnumerable<BrowserTab> tabs, bool enabled, int totalKBps)
    {
        var live = tabs.Where(t => t.Core != null).ToList();
        var awake = Math.Max(1, live.Count(t => !t.IsSleeping));
        // -1 means "no throttling" to the DevTools protocol.
        double bytesPerSecond = enabled ? Math.Max(16, totalKBps / (double)awake) * 1024 : -1;
        var json = string.Create(CultureInfo.InvariantCulture,
            $"{{\"offline\":false,\"latency\":0,\"downloadThroughput\":{bytesPerSecond},\"uploadThroughput\":{bytesPerSecond}}}");

        foreach (var tab in live)
        {
            try
            {
                var core = tab.Core!;
                // Emulation only takes effect while the Network domain is enabled. Keep its DevTools
                // buffers tiny: nobody reads them, and the defaults hold up to 100 MB of bodies.
                if (enabled)
                    await core.CallDevToolsProtocolMethodAsync("Network.enable",
                        "{\"maxTotalBufferSize\":1,\"maxResourceBufferSize\":1,\"maxPostDataSize\":0}");
                await core.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions", json);
                if (!enabled) await core.CallDevToolsProtocolMethodAsync("Network.disable", "{}");
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // Tab torn down mid-call; it gets the current setting next time it is created.
            }
        }
    }
}
