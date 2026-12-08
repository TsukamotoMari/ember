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
    private bool _isLoading, _isSleeping, _isDiscarded, _isAudible, _isMuted, _isActive;
    private double _memoryMb, _cpuPercent;
    private int _blockedCount;

    public WebView2? View { get; internal set; }
    public CoreWebView2? Core => View?.CoreWebView2;

    internal string? PendingUrl { get; set; }
    internal Task? CreationTask { get; set; }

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
    public double MemoryMb { get => _memoryMb; set => Set(ref _memoryMb, value); }
    public double CpuPercent { get => _cpuPercent; set => Set(ref _cpuPercent, value); }
    public int BlockedCount { get => _blockedCount; set => Set(ref _blockedCount, value); }

    public bool IsNewTabPage => IsNewTab(Url);
    /// <summary>What the address bar shows: blank for the new tab page.</summary>
    public string DisplayUrl => IsNewTabPage ? "" : Url;

    public static bool IsNewTab(string? url) =>
        url != null && url.StartsWith("https://" + NewTabHost + "/", StringComparison.OrdinalIgnoreCase);
}
