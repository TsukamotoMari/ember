using System.Windows;
using Ember.Features.Cleaner;
using Ember.Features.Downloads;
using Ember.Features.NewTab;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Settings;

/// <summary>GX Cleaner page: what the browser has stored, and clearing it.</summary>
public partial class SettingsWindow
{
    private async Task LoadCleanerAsync()
    {
        HistoryDetail.Text = Count(_host.History.Entries.Count(), "page");
        DownloadsDetail.Text = Count(DownloadStore.For(_host).Items.Count(i => !i.IsRunning), "finished download");
        var usage = await Task.Run(ProfileUsage.Measure);
        CacheDetail.Text = SizeText.Format(usage.Cache);
        SiteDataDetail.Text = SizeText.Format(usage.SiteData) + " · signs you out of sites";
        CleanerTotal.Text = $"{SizeText.Format(usage.Cache + usage.SiteData)} of cache and site data on disk.";
    }

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var history = ClearHistory.IsChecked == true;
        var downloads = ClearDownloads.IsChecked == true;
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (history) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (ClearCache.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (ClearCookies.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage;
        if (downloads) kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;
        if (ClearAutofill.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave;
        var closedTabs = ClearClosedTabs.IsChecked == true;
        if (kinds == 0)
        {
            if (closedTabs) ForgetClosedTabs();
            ClearStatus.Text = closedTabs ? "Done." : "Nothing selected.";
            return;
        }
        if (Profile is not { } profile)
        {
            ClearStatus.Text = "Open a tab first, then try again.";
            return;
        }

        TimeSpan? span = RangeBox.SelectedIndex switch
        {
            0 => TimeSpan.FromHours(1),
            1 => TimeSpan.FromDays(1),
            2 => TimeSpan.FromDays(7),
            _ => null,
        };
        ClearButton.IsEnabled = false;
        ClearStatus.Text = "Cleaning…";
        try
        {
            var before = await Task.Run(ProfileUsage.Measure);
            if (span is { } range) await profile.ClearBrowsingDataAsync(kinds, DateTime.Now - range, DateTime.Now);
            else await profile.ClearBrowsingDataAsync(kinds);

            if (downloads) DownloadStore.For(_host).ClearFinished(span is { } age ? DateTime.UtcNow - age : null);
            if (history) ClearEmberHistory(span);
            if (closedTabs) ForgetClosedTabs();

            var after = await Task.Run(ProfileUsage.Measure);
            var freed = before.Cache + before.SiteData - after.Cache - after.SiteData;
            ClearStatus.Text = freed >= 1024 ? $"Done. Freed {SizeText.Format(freed)}." : "Done.";
            await LoadCleanerAsync();
        }
        catch (Exception ex) when (IsExtensionError(ex))
        {
            ClearStatus.Text = "Couldn't clear data: " + ex.Message;
        }
        finally
        {
            ClearButton.IsEnabled = true;
        }
    }

    /// <summary>The Ctrl+Shift+T list of every window. It has no timestamps, so the time range doesn't apply.</summary>
    private static void ForgetClosedTabs()
    {
        foreach (var host in FeatureHosts.All) host.Tabs.ClearRecentlyClosed();
    }

    private void ClearEmberHistory(TimeSpan? span)
    {
        if (span is { } range)
        {
            var since = DateTime.UtcNow - range;
            foreach (var entry in _host.History.Entries.Where(x => x.LastVisitUtc >= since).ToList())
                _host.History.Remove(entry);
        }
        else
        {
            _host.History.Clear();
        }
        _host.History.Flush();
        NewTabBridge.Refresh();
    }
}
