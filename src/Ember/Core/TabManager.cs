using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Ember.Core;

/// <summary>
/// Owns tab lifecycle: create, activate, sleep (suspend), discard (unload), close.
/// All WebView2 controls are stacked in one host panel; only the active one is visible.
/// Background tabs use Visibility.Hidden (not Collapsed) so their HWND still gets created.
/// </summary>
public sealed class TabManager
{
    private readonly Panel _host;
    private readonly CoreWebView2Environment _env;
    private readonly Stack<string> _recentlyClosed = new();
    private readonly bool _isPrivate;

    /// <summary>Closed tabs whose view is kept alive (e.g. by a running download) until their last handle goes.</summary>
    private readonly HashSet<BrowserTab> _lingering = new();

    /// <param name="isPrivate">InPrivate tabs: cookies, cache and storage live in memory and vanish with the last private tab.</param>
    public TabManager(Panel host, CoreWebView2Environment env, bool isPrivate = false)
    {
        _host = host;
        _env = env;
        _isPrivate = isPrivate;
    }

    public ObservableCollection<BrowserTab> Tabs { get; } = new();

    /// <summary>True if any tab, open or already closed, is kept alive (e.g. a download is running).</summary>
    public bool HasKeptAliveTabs => _lingering.Count > 0 || Tabs.Any(t => t.IsKeptAlive);
    public BrowserTab? Active { get; private set; }

    public event EventHandler<BrowserTab>? ActiveChanged;
    /// <summary>Fires each time a tab gets a fresh CoreWebView2 (first creation and after a discard).</summary>
    public event EventHandler<BrowserTab>? CoreCreated;
    public event EventHandler<BrowserTab>? TabClosed;
    /// <summary>Main-frame navigation completed successfully.</summary>
    public event EventHandler<BrowserTab>? PageVisited;
    public event EventHandler<BrowserTab>? FullScreenChanged;

    public async Task<BrowserTab> OpenAsync(string? url, bool activate = true, int index = -1)
    {
        var tab = new BrowserTab { PendingUrl = url ?? BrowserTab.NewTabUrl, Url = url ?? BrowserTab.NewTabUrl };
        Insert(tab, index);
        if (activate) Activate(tab);
        await EnsureViewAsync(tab);
        return tab;
    }

    /// <summary>Adds a tab that only loads when first activated (session restore, imported tabs).</summary>
    public BrowserTab AddUnloaded(string url, string? title = null, bool pinned = false)
    {
        if (string.IsNullOrWhiteSpace(title)) title = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        var tab = new BrowserTab { PendingUrl = url, Url = url, Title = title, IsDiscarded = true, IsPinned = pinned };
        Insert(tab, -1);
        return tab;
    }

    private void Insert(BrowserTab tab, int index)
    {
        tab.KeepAliveReleased += OnKeepAliveReleased;
        if (index < 0 || index > Tabs.Count) Tabs.Add(tab);
        else Tabs.Insert(index, tab);
    }

    public void Activate(BrowserTab tab)
    {
        if (Active == tab) return;
        var previous = Active;
        Active = tab;

        if (previous != null)
        {
            previous.IsActive = false;
            previous.LastActiveUtc = DateTime.UtcNow;
            if (previous.View != null) previous.View.Visibility = Visibility.Hidden;
        }

        tab.IsActive = true;
        tab.LastActiveUtc = DateTime.UtcNow;
        if (tab.IsSleeping) Wake(tab);

        if (tab.View == null)
        {
            tab.IsDiscarded = false;
            _ = EnsureViewAsync(tab);
        }
        else
        {
            tab.View.Visibility = Visibility.Visible;
            tab.View.Focus();
        }

        ActiveChanged?.Invoke(this, tab);
    }

    public void ActivateRelative(int delta)
    {
        if (Active == null || Tabs.Count < 2) return;
        var i = (Tabs.IndexOf(Active) + delta + Tabs.Count) % Tabs.Count;
        Activate(Tabs[i]);
    }

    public void Close(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;

        if (!string.IsNullOrEmpty(tab.Url) && !tab.IsNewTabPage) _recentlyClosed.Push(tab.Url);
        Tabs.RemoveAt(index);
        if (tab.IsKeptAlive && tab.View is { } view)
        {
            // A download is still writing through this view: disposing it would orphan the download.
            view.Visibility = Visibility.Hidden;
            if (tab.Core is { } core) core.IsMuted = true;
            _lingering.Add(tab);
        }
        else DisposeView(tab);
        TabClosed?.Invoke(this, tab);

        if (Active != tab) return;
        Active = null;
        if (Tabs.Count == 0) _ = OpenAsync(null);
        else Activate(Tabs[Math.Min(index, Tabs.Count - 1)]);
    }

    public void SetPinned(BrowserTab tab, bool pinned)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0 || tab.IsPinned == pinned) return;
        tab.IsPinned = pinned;
        // Pinned tabs form a block at the start. Either way the tab lands on that block's edge:
        // pinning appends it to the block, unpinning makes it the first unpinned tab.
        var to = Math.Min(Tabs.Count(t => t.IsPinned && t != tab), Tabs.Count - 1);
        if (to != from) Tabs.Move(from, to);
    }

    public Task<BrowserTab> DuplicateAsync(BrowserTab tab) =>
        OpenAsync(tab.PendingUrl ?? tab.Url, activate: true, index: Tabs.IndexOf(tab) + 1);

    /// <summary>Closes every unpinned tab except <paramref name="keep"/>.</summary>
    public void CloseOthers(BrowserTab keep)
    {
        foreach (var tab in Tabs.Where(t => t != keep && !t.IsPinned).ToList()) Close(tab);
        Activate(keep);
    }

    public void CloseToTheRight(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        foreach (var t in Tabs.Skip(index + 1).Where(t => !t.IsPinned).ToList()) Close(t);
    }

    public void ReopenClosed()
    {
        if (_recentlyClosed.Count > 0) _ = OpenAsync(_recentlyClosed.Pop());
    }

    /// <summary>Suspend a background tab: timers and animations stop, memory can be reclaimed.</summary>
    public async Task<bool> SleepAsync(BrowserTab tab)
    {
        if (tab == Active || tab.IsSleeping || tab.IsKeptAlive || tab.Core is not { } core || core.IsDocumentPlayingAudio) return false;
        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            tab.IsSleeping = await core.TrySuspendAsync();
        }
        catch (COMException)
        {
            // Thrown when the WebView is still visible or mid-teardown; not fatal, just skip this tab.
            tab.IsSleeping = false;
        }
        return tab.IsSleeping;
    }

    public void Wake(BrowserTab tab)
    {
        if (tab.Core is { } core)
        {
            core.Resume();
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
        }
        tab.IsSleeping = false;
    }

    /// <summary>Fully unload a background tab. It reloads its last URL when activated again.</summary>
    public void Discard(BrowserTab tab)
    {
        if (tab == Active || tab.View == null || tab.IsKeptAlive || tab.CreationTask is { IsCompleted: false }) return;
        tab.PendingUrl = tab.Url;
        DisposeView(tab);
        tab.IsSleeping = false;
        tab.IsDiscarded = true;
        tab.MemoryMb = 0;
        tab.CpuPercent = 0;
    }

    private void DisposeView(BrowserTab tab)
    {
        if (tab.View is { } view)
        {
            _host.Children.Remove(view);
            view.Dispose();
        }
        tab.View = null;
        tab.CreationTask = null;
    }

    private void OnKeepAliveReleased(BrowserTab tab)
    {
        if (!_host.Dispatcher.CheckAccess())
        {
            _host.Dispatcher.BeginInvoke(() => OnKeepAliveReleased(tab));
            return;
        }
        // A new handle may have been taken between the release and this dispatch.
        if (tab.IsKeptAlive || !_lingering.Remove(tab)) return;
        DisposeView(tab);
    }

    /// <summary>
    /// A tab opened only to download (target=_blank link or popup) would otherwise sit there as a blank tab
    /// showing the file URL. Close it after the download handlers have run; a feature holding a keep-alive
    /// handle keeps the view (and the download) going in the background.
    /// </summary>
    private void OnDownloadStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e)
    {
        if (core.CanGoBack) return;
        var source = core.Source;
        if (source != "about:blank" && source != e.DownloadOperation.Uri) return;
        _host.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (Tabs.Contains(tab) && tab.Core == core && !core.CanGoBack) Close(tab);
        });
    }

    private Task EnsureViewAsync(BrowserTab tab) => tab.CreationTask ??= CreateViewAsync(tab, navigate: true);

    private async Task CreateViewAsync(BrowserTab tab, bool navigate)
    {
        var view = new WebView2
        {
            Visibility = tab == Active ? Visibility.Visible : Visibility.Hidden,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 14, 14, 18),
        };
        tab.View = view;
        _host.Children.Add(view);

        var options = _env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = _isPrivate;
        await view.EnsureCoreWebView2Async(_env, options);

        // The tab may have been closed while the WebView was initializing.
        if (!Tabs.Contains(tab) || tab.View != view) return;

        var core = view.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(BrowserTab.NewTabHost, Paths.NewTabAssets,
            CoreWebView2HostResourceAccessKind.Allow);

        core.DocumentTitleChanged += (_, _) =>
            tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? core.Source : core.DocumentTitle;
        core.SourceChanged += (_, _) => tab.Url = core.Source;
        core.FaviconChanged += (_, _) =>
            tab.FaviconUrl = string.IsNullOrEmpty(core.FaviconUri) ? null : core.FaviconUri;
        core.NavigationStarting += (_, _) =>
        {
            tab.IsLoading = true;
            tab.BlockedCount = 0;
        };
        core.NavigationCompleted += (_, e) =>
        {
            tab.IsLoading = false;
            if (e.IsSuccess) PageVisited?.Invoke(this, tab);
        };
        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsAudible = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(tab, e);
        WebViewFixes.DetachHostWindowClose(view); // else window.close() in a popup closes the whole Ember window
        core.WindowCloseRequested += (_, _) => Close(tab);
        core.DownloadStarting += (_, e) => OnDownloadStarting(tab, core, e);
        core.ContainsFullScreenElementChanged += (_, _) => FullScreenChanged?.Invoke(this, tab);
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"WebView2 process failed: {e.ProcessFailedKind} ({e.Reason}, exit {e.ExitCode})");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                tab.Title = "Tab crashed - press reload";
                tab.IsLoading = false;
            }
        };

        CoreCreated?.Invoke(this, tab);

        if (navigate && tab.PendingUrl != null)
        {
            var url = tab.PendingUrl;
            tab.PendingUrl = null;
            core.Navigate(url);
        }
    }

    private async void OnNewWindowRequested(BrowserTab opener, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Host popups/target=_blank as a new tab next to the opener, keeping window.opener intact.
        var deferral = e.GetDeferral();
        try
        {
            var tab = new BrowserTab { Url = e.Uri, Title = e.Uri };
            Insert(tab, Tabs.IndexOf(opener) + 1);
            Activate(tab);
            tab.CreationTask = CreateViewAsync(tab, navigate: false);
            await tab.CreationTask;
            if (tab.Core != null)
            {
                e.NewWindow = tab.Core;
                e.Handled = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
