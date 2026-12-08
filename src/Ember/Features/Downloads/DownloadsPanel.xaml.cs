using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Ember.Core;

namespace Ember.Features.Downloads;

public partial class DownloadsPanel : UserControl, ISidePanelLifecycle, IDisposable
{
    private static readonly HashSet<IBrowserHost> Open = new();

    private readonly DownloadStore _store;
    private readonly IBrowserHost _host;

    public DownloadsPanel(IBrowserHost host)
    {
        _host = host;
        InitializeComponent();
        _store = DownloadStore.For(host);
        List.ItemsSource = _store.Items;
        _store.Items.CollectionChanged += OnItemsChanged;
        host.Window.Closed += (_, _) => Dispose(); // the shared store outlives this window
        UpdateEmpty();
    }

    public static bool IsOpenIn(IBrowserHost host) => Open.Contains(host);

    public void OnShown()
    {
        Open.Add(_host);
        DownloadNotifier.Seen(_host);
        Problem.Text = "";
        // Files may have been moved since the panel was last open.
        List.Items.Refresh();
    }

    public void OnHidden() => Open.Remove(_host);

    public void Dispose()
    {
        Open.Remove(_host);
        _store.Items.CollectionChanged -= OnItemsChanged;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmpty();

    private void UpdateEmpty() => Empty.Visibility = _store.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static DownloadItem? Item(object sender) => (sender as FrameworkElement)?.DataContext as DownloadItem;

    private void Pause_Click(object sender, RoutedEventArgs e) => Item(sender)?.Pause();
    private void Resume_Click(object sender, RoutedEventArgs e) => Item(sender)?.Resume();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Item(sender)?.Cancel();

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is { } item) _store.Remove(item);
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => _store.ClearFinished();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { CanOpen: true } item) return;
        if (!File.Exists(item.FilePath))
        {
            Problem.Text = "That file has been moved or deleted.";
            return;
        }
        // Through the shell, so Windows' own checks for downloaded files still apply.
        Launch(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        var folder = Path.GetDirectoryName(item.FilePath);
        if (File.Exists(item.FilePath)) Launch(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\""));
        else if (Directory.Exists(folder)) Launch(new ProcessStartInfo(folder) { UseShellExecute = true });
        else Problem.Text = "That folder no longer exists.";
    }

    private async void Launch(ProcessStartInfo start)
    {
        Problem.Text = "";
        try
        {
            using var process = await Task.Run(() => Process.Start(start));
        }
        catch (Win32Exception ex)
        {
            // Also thrown when the user declines the security prompt.
            Problem.Text = ex.Message;
        }
    }
}
