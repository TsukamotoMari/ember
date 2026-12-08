using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Gx;

/// <summary>
/// Ties the limiters to settings and tab events:
///  - RAM limiter: over budget -> sleep the least recently used background tab (one per sample);
///    with the hard limit, discard tabs once nothing is left to sleep.
///  - Idle sleeping: background tabs idle longer than TabSleepMinutes are suspended.
///  - CPU limiter: job object hard cap.
///  - Network limiter: per-tab share of the total budget.
/// Tabs playing audio are never put to sleep or discarded.
/// </summary>
public sealed class GxController
{
    private readonly TabManager _tabs;
    private readonly EmberSettings _settings;

    public GxController(TabManager tabs, CoreWebView2Environment env, CpuLimiter cpu, EmberSettings settings)
    {
        _tabs = tabs;
        _settings = settings;
        Cpu = cpu;
        Monitor = new ResourceMonitor(env, tabs);
        Monitor.Sampled += async (_, _) => await EnforceAsync();

        _tabs.CoreCreated += async (_, _) => await ApplyNetworkAsync();
        _tabs.TabClosed += async (_, _) => await ApplyNetworkAsync();
        _tabs.ActiveChanged += (_, tab) => OnActiveChanged(tab);
    }

    public ResourceMonitor Monitor { get; }
    public CpuLimiter Cpu { get; }
    public NetworkLimiter Network { get; } = new();

    public void Start()
    {
        Cpu.Apply(_settings.CpuLimitEnabled, _settings.CpuLimitPercent);
        Monitor.Start();
    }

    /// <summary>Call after any GX setting changes.</summary>
    public async Task ApplySettingsAsync()
    {
        Cpu.Apply(_settings.CpuLimitEnabled, _settings.CpuLimitPercent);
        await ApplyNetworkAsync();
        _settings.Save();
    }

    public Task ApplyNetworkAsync() =>
        Network.ApplyAsync(_tabs.Tabs, _settings.NetLimitEnabled, _settings.NetLimitKBps);

    private void OnActiveChanged(BrowserTab active)
    {
        if (!_settings.RamLimitEnabled) return;
        // Ask background tabs to trim caches; the active tab gets full priority.
        foreach (var tab in _tabs.Tabs)
        {
            if (tab.Core is not { } core || tab.IsSleeping) continue;
            core.MemoryUsageTargetLevel = tab == active
                ? CoreWebView2MemoryUsageTargetLevel.Normal
                : CoreWebView2MemoryUsageTargetLevel.Low;
        }
    }

    private bool _enforcing;

    private async Task EnforceAsync()
    {
        if (_enforcing) return;
        _enforcing = true;
        try
        {
            var sleptAny = false;
            if (_settings.TabSleepMinutes > 0)
            {
                var cutoff = DateTime.UtcNow.AddMinutes(-_settings.TabSleepMinutes);
                foreach (var tab in Background().Where(t => t.LastActiveUtc < cutoff).ToList())
                    sleptAny |= await _tabs.SleepAsync(tab);
            }

            if (_settings.RamLimitEnabled && Monitor.TotalMemoryMb > _settings.RamLimitMb)
            {
                // One step per sample: memory readings lag, so reacting gradually avoids over-killing tabs.
                var victim = Background().OrderBy(t => t.LastActiveUtc).FirstOrDefault();
                if (victim != null)
                {
                    sleptAny |= await _tabs.SleepAsync(victim);
                }
                else if (_settings.RamHardLimit)
                {
                    var discard = _tabs.Tabs
                        .Where(t => !t.IsActive && t.View != null && !t.IsAudible)
                        .OrderBy(t => t.LastActiveUtc)
                        .FirstOrDefault();
                    if (discard != null) _tabs.Discard(discard);
                }
            }

            if (sleptAny && _settings.NetLimitEnabled) await ApplyNetworkAsync();
        }
        finally
        {
            _enforcing = false;
        }
    }

    /// <summary>Background tabs that are loaded, awake and not playing audio.</summary>
    private IEnumerable<BrowserTab> Background() =>
        _tabs.Tabs.Where(t => !t.IsActive && t.Core != null && !t.IsSleeping && !t.IsAudible);
}
