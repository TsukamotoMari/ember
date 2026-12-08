using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ember.Core;
using Ember.Services;

namespace Ember.UI;

public partial class BookmarksPanel : UserControl, ISidePanelLifecycle
{
    private readonly IBrowserHost _host;

    public BookmarksPanel(IBrowserHost host)
    {
        InitializeComponent();
        _host = host;
    }

    public void OnShown()
    {
        _host.Bookmarks.Changed += OnChanged;
        Refresh();
    }

    public void OnHidden() => _host.Bookmarks.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var q = SearchBox.Text.Trim();
        var items = q.Length == 0 ? _host.Bookmarks.Items : _host.Bookmarks.Search(q, int.MaxValue);
        List.ItemsSource = items.OrderByDescending(b => b.AddedUtc).ToList();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Tabs.Active is { IsNewTabPage: false } tab && !_host.Bookmarks.IsBookmarked(tab.Url))
            _host.Bookmarks.Toggle(tab.Url, tab.Title);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Bookmark b) _host.Bookmarks.Remove(b);
    }

    private void List_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindButton(d)) return; // remove button handles itself
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not Bookmark b) return;
        if (e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            _ = _host.OpenTabAsync(b.Url, activate: false);
        else if (e.ChangedButton == MouseButton.Left)
            _host.NavigateActive(b.Url);
    }

    private static bool FindButton(DependencyObject d)
    {
        for (var cur = d; cur != null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
        {
            if (cur is Button) return true;
            if (cur is ListBoxItem) return false;
        }
        return false;
    }
}
