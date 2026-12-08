using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Ember.Core;

/// <summary>
/// One browser tab. The WebView2 control is created lazily and may be disposed when the tab is
/// discarded by the RAM limiter; <see cref="PendingUrl"/> holds what to load when it comes back.
/// </summary>
public sealed class BrowserTab : ObservableObject
{
    public const string NewTabHost = "ember.newtab";
    public const string NewTabUrl = "https://" + NewTabHost + "/index.html";

    private string _title = "New Tab";
    private string _url = "";
    private string? _faviconUrl;
    private bool _isLoading, _isSleeping, _isDiscarded, _isAudible, _isMuted, _isActive, _isPinned;
    private double _memoryMb, _cpuPercent;
    private int _blockedCount;

    public WebView2? View { get; internal set; }
    public CoreWebView2? Core => View?.CoreWebView2;

    internal string? PendingUrl { get; set; }
    internal Task? CreationTask { get; set; }

    private int _keepAliveCount;

    /// <summary>True while a <see cref="KeepViewAlive"/> handle is undisposed.</summary>
    public bool IsKeptAlive => Volatile.Read(ref _keepAliveCount) > 0;

    /// <summary>Raised (on any thread) when the last keep-alive handle is disposed.</summary>
    internal event Action<BrowserTab>? KeepAliveReleased;

    /// <summary>
    /// Keeps this tab's WebView (and so its downloads) alive: while any handle is undisposed the tab is
    /// never slept or discarded, and closing it only hides and mutes the view; the view is disposed when the
    /// last handle goes. Dispose the handle when the work finishes. Disposing twice is harmless.
    /// </summary>
    public IDisposable KeepViewAlive()
    {
        Interlocked.Increment(ref _keepAliveCount);
        return new KeepAliveHandle(this);
    }

    private sealed class KeepAliveHandle(BrowserTab tab) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            if (Interlocked.Decrement(ref tab._keepAliveCount) == 0) tab.KeepAliveReleased?.Invoke(tab);
        }
    }

    public DateTime LastActiveUtc { get; internal set; } = DateTime.UtcNow;

    public string Title { get => _title; set => Set(ref _title, value); }

    public string Url
    {
        get => _url;
        set
        {
            if (Set(ref _url, value))
            {
                Raise(nameof(IsNewTabPage));
                Raise(nameof(DisplayUrl));
            }
        }
    }

    public string? FaviconUrl { get => _faviconUrl; set => Set(ref _faviconUrl, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public bool IsSleeping { get => _isSleeping; set => Set(ref _isSleeping, value); }
    public bool IsDiscarded { get => _isDiscarded; set => Set(ref _isDiscarded, value); }
    public bool IsAudible { get => _isAudible; set => Set(ref _isAudible, value); }
    public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    /// <summary>Pinned tabs are icon-only, kept at the start of the strip and survive "close other tabs".</summary>
    public bool IsPinned { get => _isPinned; set => Set(ref _isPinned, value); }

    private TabGroup? _group;
    private bool _isGroupStart, _isInCollapsedGroup;

    /// <summary>The tab group this tab belongs to. Change it through TabManager so the strip stays consistent.</summary>
    public TabGroup? Group { get => _group; internal set => Set(ref _group, value); }

    /// <summary>First tab of its group: the strip draws the group chip in front of it.</summary>
    public bool IsGroupStart { get => _isGroupStart; internal set => Set(ref _isGroupStart, value); }

    /// <summary>Its group is collapsed: only the chip shows.</summary>
    public bool IsInCollapsedGroup { get => _isInCollapsedGroup; internal set => Set(ref _isInCollapsedGroup, value); }
    public double MemoryMb { get => _memoryMb; set => Set(ref _memoryMb, value); }
    public double CpuPercent { get => _cpuPercent; set => Set(ref _cpuPercent, value); }
    public int BlockedCount { get => _blockedCount; set => Set(ref _blockedCount, value); }

    public bool IsNewTabPage => IsNewTab(Url);
    /// <summary>What the address bar shows: blank for the new tab page.</summary>
    public string DisplayUrl => IsNewTabPage ? "" : Url;

    public static bool IsNewTab(string? url) =>
        url != null && url.StartsWith("https://" + NewTabHost + "/", StringComparison.OrdinalIgnoreCase);
}
