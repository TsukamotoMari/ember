using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Ember.Core;
using Ember.Services;
using Microsoft.Web.WebView2.Core;

namespace Ember.UI;

public partial class HistoryPanel : UserControl, ISidePanelLifecycle
{
    private readonly IBrowserHost _host;

    public HistoryPanel(IBrowserHost host)
    {
        InitializeComponent();
        _host = host;
    }

    public void OnShown()
    {
        _host.History.Changed += OnHistoryChanged;
        Refresh();
        SearchBox.Focus();
    }

    public void OnHidden() => _host.History.Changed -= OnHistoryChanged;

    private void OnHistoryChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var q = SearchBox.Text.Trim();
        List.ItemsSource = q.Length == 0
            ? _host.History.Entries.Take(500).ToList()
            : _host.History.Search(q, 500).ToList();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not HistoryEntry entry) return;
        if (e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            _ = _host.OpenTabAsync(entry.Url, activate: false);
        else if (e.ChangedButton == MouseButton.Left)
            _host.NavigateActive(entry.Url);
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && List.SelectedItem is HistoryEntry entry) _host.History.Remove(entry);
        if (e.Key == Key.Enter && List.SelectedItem is HistoryEntry open) _host.NavigateActive(open.Url);
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), "Clear all browsing history?", "Ember",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _host.History.Clear();
        if (_host.Tabs.Active?.Core is { } core)
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory);
    }
}

/// <summary>Formats a UTC timestamp as a short local time ("14:05" today, "Mar 3 14:05" otherwise).</summary>
public sealed class LocalTimeConverter : IValueConverter
{
    public static readonly LocalTimeConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not DateTime utc) return "";
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("t", culture) : local.ToString("MMM d, t", culture);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
