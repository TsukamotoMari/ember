using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ember.Core;
using Ember.Features.Mods;
using Ember.Features.Video;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features;

/// <summary>
/// The scripts features add to every page in a tab (video pop-out button, mods). They follow settings:
/// <see cref="RefreshAll"/> re-registers them, and pages pick the change up on their next load.
/// </summary>
internal static class PageScripts
{
    private sealed class Registration
    {
        public List<string> Ids { get; } = [];
        public Task Pending { get; set; } = Task.CompletedTask;
    }

    private static readonly ConditionalWeakTable<CoreWebView2, Registration> Registered = new();

    public static void Apply(CoreWebView2 core)
    {
        var registration = Registered.GetOrCreateValue(core);
        registration.Pending = ApplyAsync(core, registration, registration.Pending);
    }

    public static void RefreshAll()
    {
        foreach (var (_, tab) in FeatureHosts.Tabs)
            if (tab.Core is { } core) Apply(core);
    }

    private static IEnumerable<string> Current()
    {
        var settings = EmberSettings.Current;
        if (settings.VideoPipButton) yield return PipScript.Source;
        if (ModScript.Build(settings.EnabledModPresets, settings.UserMods) is { } mods) yield return mods;
    }

    private static async Task ApplyAsync(CoreWebView2 core, Registration registration, Task previous)
    {
        await previous;
        try
        {
            foreach (var id in registration.Ids) core.RemoveScriptToExecuteOnDocumentCreated(id);
            registration.Ids.Clear();
            // All requested before the first await, so a new tab has them before it starts navigating.
            var added = Current().Select(core.AddScriptToExecuteOnDocumentCreatedAsync).ToList();
            registration.Ids.AddRange(await Task.WhenAll(added));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            // The tab was closed or unloaded meanwhile.
        }
    }
}
