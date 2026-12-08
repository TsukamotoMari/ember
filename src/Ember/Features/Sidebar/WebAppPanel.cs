using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ember.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Ember.Features.Sidebar;

/// <summary>
/// A messenger or media site docked in the side panel. The WebView is created the first time the panel
/// opens and shares the browser profile (so logins carry over). While hidden it is suspended to save
/// CPU and memory, unless it is playing audio or using the microphone/camera.
/// </summary>
public sealed class WebAppPanel : Grid, ISidePanelLifecycle, IDisposable
{
    /// <summary>Grace period so a gap between songs doesn't freeze the player.</summary>
    private static readonly TimeSpan SuspendDelay = TimeSpan.FromSeconds(20);

    // Remembers captured media so a silent voice call is never suspended.
    private const string CaptureProbe = """
        (() => {
          const md = navigator.mediaDevices;
          if (!md || window.__emberLive) return;
          const tracks = new Set();
          window.__emberLive = () => [...tracks].some(t => t.readyState === 'live');
          for (const name of ['getUserMedia', 'getDisplayMedia']) {
            const original = md[name]?.bind(md);
            if (!original) continue;
            md[name] = async (...args) => {
              const stream = await original(...args);
              stream.getTracks().forEach(t => tracks.add(t));
              return stream;
            };
          }
        })();
        """;

    private static readonly List<WebAppPanel> Live = [];

    private readonly IBrowserHost _host;
    private readonly WebApp _app;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _suspendTimer;
    private WebView2? _view;
    private bool _shown;
    private bool _disposed;

    public WebAppPanel(IBrowserHost host, WebApp app)
    {
        _host = host;
        _app = app;
        _status = new TextBlock
        {
            Text = $"Loading {app.Name}…",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24),
        };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Ember.TextDim");
        Children.Add(_status);

        _suspendTimer = new DispatcherTimer { Interval = SuspendDelay };
        _suspendTimer.Tick += async (_, _) => await TrySuspendAsync();

        Live.Add(this);
        host.Window.Closed += (_, _) => Dispose();
    }

    /// <summary>Every loaded sidebar app in every window (for the panic button).</summary>
    public static IEnumerable<CoreWebView2?> Cores => Live.Select(p => p.Core);

    private CoreWebView2? Core => _view?.CoreWebView2;

    public void OnShown()
    {
        _shown = true;
        _suspendTimer.Stop();
        if (_view == null)
        {
            _ = CreateAsync();
            return;
        }
        if (Core is { } core)
        {
            if (core.IsSuspended) core.Resume();
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        _view.Visibility = Visibility.Visible;
    }

    public void OnHidden()
    {
        _shown = false;
        if (_view == null) return;
        _view.Visibility = Visibility.Hidden; // suspension requires an invisible controller
        if (_host.Settings.SuspendSidebarApps) _suspendTimer.Start();
    }

    private async Task CreateAsync()
    {
        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 14, 14, 18) };
        _view = view;
        Children.Add(view);
        try
        {
            await view.EnsureCoreWebView2Async(_host.WebEnvironment);
            if (_disposed) return;
            WebViewFixes.DetachHostWindowClose(view); // an app calling window.close() must not close Ember
            var core = view.CoreWebView2;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CaptureProbe);
            core.NewWindowRequested += OnNewWindowRequested;
            SidebarAdBlock.Attach(_host, core, _app.Url);
            Downloads.DownloadStore.Attach(_host, core);
            core.IsDocumentPlayingAudioChanged += (_, _) =>
            {
                // Music stopped while hidden: start the countdown again.
                if (!_shown && !core.IsDocumentPlayingAudio && _host.Settings.SuspendSidebarApps)
                {
                    _suspendTimer.Stop();
                    _suspendTimer.Start();
                }
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) _status.Visibility = Visibility.Collapsed;
            };
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited && !_disposed) core.Reload();
            };
            core.Navigate(_app.Url);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            if (_disposed) return;
            Children.Remove(view);
            view.Dispose();
            _view = null; // retried next time the panel opens
            _status.Text = $"{_app.Name} couldn't start. Close and reopen this panel to try again.";
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Sized popups are sign-in or call windows that need window.opener: let WebView2 host them.
        if (e.WindowFeatures.HasSize) return;
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var url = uri.AbsoluteUri;
            Dispatcher.BeginInvoke(() => _host.OpenTabAsync(url));
        }
    }

    private async Task TrySuspendAsync()
    {
        _suspendTimer.Stop();
        if (_shown || Core is not { } core || core.IsSuspended) return;
        try
        {
            var live = core.IsDocumentPlayingAudio
                || await core.ExecuteScriptAsync("!!(window.__emberLive && window.__emberLive())") == "true";
            if (_shown || _disposed) return;
            if (live)
            {
                _suspendTimer.Start(); // check again later
                return;
            }
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            await core.TrySuspendAsync();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // Mid-navigation or tearing down: leave it running.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Live.Remove(this);
        _suspendTimer.Stop();
        if (_view == null) return;
        Children.Remove(_view);
        _view.Dispose();
        _view = null;
    }
}
