using System.Reflection;
using Microsoft.Web.WebView2.Wpf;

namespace Ember.Core;

/// <summary>Workarounds for behaviour of the WPF WebView2 control that a tabbed browser can't live with.</summary>
public static class WebViewFixes
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    internal const string BaseTypeName = "WebView2Base";
    internal const string CloseHandlerName = "CoreWebView2_WindowCloseRequested";

    /// <summary>
    /// The WPF control closes its whole host <see cref="System.Windows.Window"/> when a page calls window.close().
    /// Chromium does that for download-only popups and OAuth popups do it themselves, so without this a
    /// target=_blank download link or a sign-in popup closes the Ember window. Removes that private handler;
    /// handle <c>CoreWebView2.WindowCloseRequested</c> yourself if the page should go away.
    /// Call after <c>EnsureCoreWebView2Async</c> completes. Returns false (and logs) if the SDK changed.
    /// </summary>
    /// <remarks>Reflection on a private member: no public API exists. Ember.Tests asserts the member still exists.</remarks>
    public static bool DetachHostWindowClose(WebView2 view)
    {
        if (view.CoreWebView2 is not { } core) return false;
        var inner = FindBaseField()?.GetValue(view);
        var method = inner?.GetType().GetMethod(CloseHandlerName, Hidden);
        if (inner == null || method == null)
        {
            Log.Warn("WebView2 window-close handler not found; pages calling window.close() may close the window");
            return false;
        }
        core.WindowCloseRequested -= method.CreateDelegate<EventHandler<object>>(inner);
        return true;
    }

    internal static FieldInfo? FindBaseField() =>
        typeof(WebView2).GetFields(Hidden).FirstOrDefault(f => f.FieldType.Name == BaseTypeName);
}
