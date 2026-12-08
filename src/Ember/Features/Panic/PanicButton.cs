using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Ember.Core;
using Ember.Features.Sidebar;
using Ember.Features.Sounds;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Panic;

/// <summary>
/// One key hides everything: mutes every tab and sidebar app in every window, then minimizes the
/// windows (or switches to a chosen safe page). Pressing it again does the same; Shift + the key
/// restores the sound that was muted.
/// </summary>
public static class PanicButton
{
    /// <summary>Function keys that don't collide with the browser's own shortcuts.</summary>
    public static IReadOnlyList<string> Keys { get; } = ["F1", "F2", "F3", "F4", "F7", "F8", "F9", "F10"];

    private static readonly HashSet<CoreWebView2> Muted = new();

    public static void Attach(Window window, IBrowserHost host) => window.PreviewKeyDown += (_, e) => OnKey(host, e);

    private static void OnKey(IBrowserHost host, KeyEventArgs e)
    {
        var settings = host.Settings;
        if (!settings.PanicEnabled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!Enum.TryParse<Key>(settings.PanicKey, out var panicKey) || key != panicKey) return;

        var modifiers = Keyboard.Modifiers;
        if (modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return; // leaves Alt+F4 alone
        e.Handled = true;
        if (e.IsRepeat) return;
        if (modifiers == ModifierKeys.Shift) Restore();
        else Trigger(host);
    }

    public static void Trigger(IBrowserHost host)
    {
        SoundService.Hush();
        var cores = FeatureHosts.Tabs.Select(x => x.Tab.View?.CoreWebView2).Concat(WebAppPanel.Cores).ToList();
        foreach (var core in cores)
        {
            if (core == null) continue;
            Try(() =>
            {
                if (core.IsMuted) return; // muted by the user: leave it that way on restore
                core.IsMuted = true;
                Muted.Add(core);
            });
        }

        var safe = SafeUrl(host.Settings.PanicSafeUrl);
        // Closes the settings window too; it could be showing anything.
        foreach (var window in Application.Current.Windows.OfType<Settings.SettingsWindow>().ToList()) window.Close();
        foreach (var window in Application.Current.Windows.OfType<Window>().ToList())
        {
            if (safe != null && window == host.Window) continue;
            if (window.IsVisible) window.WindowState = WindowState.Minimized;
        }
        if (safe == null) return;

        host.ToggleSidePanel(""); // an id that doesn't exist: closes whatever panel is open
        var open = host.Tabs.Tabs.FirstOrDefault(t => string.Equals(t.Url, safe, StringComparison.OrdinalIgnoreCase));
        if (open != null) host.Tabs.Activate(open);
        else _ = host.OpenTabAsync(safe);
    }

    public static void Restore()
    {
        foreach (var core in Muted) Try(() => core.IsMuted = false);
        Muted.Clear();
    }

    /// <summary>The normalized address, or null when blank or not a web address.</summary>
    public static string? SafeUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.')
            ? uri.AbsoluteUri
            : null;
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // The tab was closed or unloaded.
        }
    }
}
