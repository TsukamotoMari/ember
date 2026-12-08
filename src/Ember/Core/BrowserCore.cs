using Ember.Gx;
using Ember.Services;
using Microsoft.Web.WebView2.Core;

namespace Ember.Core;

/// <summary>
/// App-wide state shared by every window (normal and private): one WebView2 environment (one
/// browser process group), the CPU limiter's job, the ad blocker, history and bookmarks.
/// Private windows read history/bookmarks but never write history.
/// </summary>
public static class BrowserCore
{
    private static Task<CoreWebView2Environment>? _environment;

    public static CpuLimiter Cpu { get; } = new();
    public static HistoryService History { get; private set; } = null!;
    public static BookmarkService Bookmarks { get; private set; } = null!;
    public static AdBlocker AdBlocker { get; private set; } = null!;

    /// <summary>Call once on the UI thread at startup, before any WebView2 exists.</summary>
    public static void Initialize()
    {
        // Must precede WebView2 startup so the browser's processes inherit the CPU limiter's job.
        Cpu.Initialize();
        if (!Cpu.IsAvailable) Log.Warn($"CPU limiter: {Cpu.Status}");
        History = new HistoryService();
        Bookmarks = new BookmarkService();
        AdBlocker = new AdBlocker(EmberSettings.Current.AdBlockEnabled);
        _ = UpdateAdBlockListsAsync();
    }

    /// <summary>The shared environment; created on first use. Throws WebView2RuntimeNotFoundException if the runtime is missing.</summary>
    public static Task<CoreWebView2Environment> GetEnvironmentAsync() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Paths.Profile,
            new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });

    public static void Shutdown()
    {
        History?.Flush();
        Cpu.Dispose();
    }

    private static async Task UpdateAdBlockListsAsync()
    {
        try
        {
            await AdBlocker.UpdateListsIfStaleAsync();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Warn("Ad block list update failed", ex);
        }
    }
}
