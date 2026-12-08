using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ember.Core;
using Ember.Features;
using Ember.Gx;
using Ember.Services;
using Microsoft.Web.WebView2.Core;

namespace Ember.UI;

public partial class MainWindow : Window, IBrowserHost
{
    public static readonly DependencyProperty TabWidthProperty =
        DependencyProperty.Register(nameof(TabWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(220.0));

    private readonly Dictionary<string, SidebarEntry> _sidebar = new();
    private readonly CpuLimiter _cpuLimiter = new();
    private string? _openPanelId;
    private bool _syncingSelection;
    private bool _settingAddressText;
    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private Point _dragStart;

    public MainWindow()
    {
        InitializeComponent();
        // Must happen before WebView2 starts so its processes inherit the CPU limiter's job.
        _cpuLimiter.Initialize();
        Loaded += async (_, _) => await InitializeBrowserAsync();
        StateChanged += (_, _) => UpdateWindowFrame();
        SizeChanged += (_, _) => UpdateTabWidth();
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
    }

    public double TabWidth
    {
        get => (double)GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
    }

    // IBrowserHost
    public Window Window => this;
    public CoreWebView2Environment WebEnvironment { get; private set; } = null!;
    public EmberSettings Settings => EmberSettings.Current;
    public TabManager Tabs { get; private set; } = null!;
    public HistoryService History { get; } = new();
    public BookmarkService Bookmarks { get; } = new();
    public AdBlocker AdBlocker { get; private set; } = null!;
    public GxController Gx { get; private set; } = null!;

    private async Task InitializeBrowserAsync()
    {
        try
        {
            var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true };
            WebEnvironment = await CoreWebView2Environment.CreateAsync(null, Paths.Profile, options);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("Ember needs the Microsoft Edge WebView2 Runtime.\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                "Ember", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        AdBlocker = new AdBlocker(Settings.AdBlockEnabled);
        _ = AdBlocker.UpdateListsIfStaleAsync();

        Tabs = new TabManager(TabHost, WebEnvironment);
        TabStrip.ItemsSource = Tabs.Tabs;
        Tabs.Tabs.CollectionChanged += OnTabsCollectionChanged;
        Tabs.ActiveChanged += (_, tab) => OnActiveChanged(tab);
        Tabs.CoreCreated += (_, tab) => OnCoreCreated(tab);
        Tabs.PageVisited += (_, tab) => History.Add(tab.Url, tab.Title);
        Tabs.FullScreenChanged += (_, tab) =>
        {
            if (tab == Tabs.Active) SetFullscreen(tab.Core?.ContainsFullScreenElement == true);
        };
        Bookmarks.Changed += (_, _) => UpdateNavState();

        Gx = new GxController(Tabs, WebEnvironment, _cpuLimiter, Settings);
        Gx.Start();

        BuildSidebar();
        FeatureRegistry.Initialize(this);
        await RestoreTabsAsync();
    }

    private async Task RestoreTabsAsync()
    {
        if (Settings.RestoreTabsOnStartup)
        {
            // Restored tabs start unloaded and only load when first activated: fast startup, low RAM.
            foreach (var url in Settings.SavedTabs) Tabs.AddUnloaded(url);
        }
        if (App.StartupUrl != null) await Tabs.OpenAsync(App.StartupUrl);
        else if (Tabs.Tabs.Count == 0) await Tabs.OpenAsync(null);
        else Tabs.Activate(Tabs.Tabs[0]);
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (BrowserTab tab in e.OldItems) tab.PropertyChanged -= OnTabPropertyChanged;
        if (e.NewItems != null)
            foreach (BrowserTab tab in e.NewItems) tab.PropertyChanged += OnTabPropertyChanged;
        UpdateTabWidth();
        SyncSelection();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var tab = (BrowserTab)sender!;
        if (e.PropertyName == nameof(BrowserTab.Title)) History.UpdateTitle(tab.Url, tab.Title);
        if (tab == Tabs.Active
            && e.PropertyName is nameof(BrowserTab.Url) or nameof(BrowserTab.Title)
                or nameof(BrowserTab.IsLoading) or nameof(BrowserTab.BlockedCount))
            UpdateNavState();
    }

    private void OnCoreCreated(BrowserTab tab)
    {
        AdBlocker.Attach(tab, WebEnvironment);
        tab.Core!.HistoryChanged += (_, _) =>
        {
            if (tab == Tabs.Active) UpdateNavState();
        };
        FeatureRegistry.OnTabCreated(this, tab);
    }

    private void OnActiveChanged(BrowserTab tab)
    {
        SyncSelection();
        UpdateNavState();
        if (_isFullscreen) SetFullscreen(false);
        if (tab.IsNewTabPage) FocusAddressBar();
    }

    private void SyncSelection()
    {
        _syncingSelection = true;
        TabStrip.SelectedItem = Tabs?.Active;
        _syncingSelection = false;
    }

    private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (TabStrip.SelectedItem is BrowserTab tab) Tabs.Activate(tab);
        else SyncSelection(); // never leave the strip with nothing selected
    }

    private void UpdateTabWidth()
    {
        if (Tabs == null) return;
        // Caption buttons (3 x 46), new-tab button and margins take the rest.
        var available = TabStripArea.ActualWidth - 3 * 46 - 60;
        TabWidth = Math.Clamp(available / Math.Max(1, Tabs.Tabs.Count) - 2, 40, 240);
    }

    // ----- Navigation state -----------------------------------------------------------------

    private void UpdateNavState()
    {
        var tab = Tabs?.Active;
        var core = tab?.Core;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
        ReloadButton.Content = tab?.IsLoading == true ? "" : "";
        ReloadButton.ToolTip = tab?.IsLoading == true ? "Stop" : "Reload (F5)";

        if (!AddressBox.IsKeyboardFocused) SetAddressText(tab?.DisplayUrl ?? "");

        var url = tab?.Url ?? "";
        SecurityIcon.Text = tab == null || tab.IsNewTabPage ? ""
            : url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "" : "";
        SecurityIcon.ToolTip = SecurityIcon.Text == "" ? "Connection is secure"
            : SecurityIcon.Text == "" ? "Connection is not secure" : null;

        var starred = tab != null && Bookmarks.IsBookmarked(url);
        StarButton.Content = starred ? "" : "";
        StarButton.Foreground = starred ? (Brush)FindResource("Ember.Accent") : (Brush)FindResource("Ember.TextDim");
        StarButton.IsEnabled = tab != null && !tab.IsNewTabPage;

        var blocked = tab?.BlockedCount ?? 0;
        ShieldBadge.Visibility = AdBlocker.Enabled && blocked > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShieldCount.Text = blocked > 99 ? "99+" : blocked.ToString();
        ShieldButton.Foreground = AdBlocker.Enabled ? (Brush)FindResource("Ember.Accent") : (Brush)FindResource("Ember.TextDim");
        ShieldButton.ToolTip = AdBlocker.Enabled ? $"Ad blocker on - {blocked} blocked on this page" : "Ad blocker off";

        Title = tab == null ? "Ember" : $"{tab.Title} - Ember";
    }

    private void SetAddressText(string text)
    {
        _settingAddressText = true;
        AddressBox.Text = text;
        _settingAddressText = false;
    }

    public Task<BrowserTab> OpenTabAsync(string? url, bool activate = true) =>
        Tabs.OpenAsync(url == null ? null : ResolveInput(url), activate);

    public void NavigateActive(string input)
    {
        var url = ResolveInput(input);
        if (url == null) return;
        var tab = Tabs.Active;
        if (tab == null)
        {
            _ = Tabs.OpenAsync(url);
            return;
        }
        if (tab.Core is { } core)
        {
            try
            {
                core.Navigate(url);
            }
            catch (ArgumentException)
            {
                core.Navigate(string.Format(Settings.SearchUrl, Uri.EscapeDataString(input)));
            }
        }
        else
        {
            tab.PendingUrl = url; // picked up when the WebView finishes initializing
        }
        tab.View?.Focus();
    }

    /// <summary>Turns address-bar input into a URL: explicit URLs, bare domains, or a web search.</summary>
    public string? ResolveInput(string input)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "file" or "about" or "edge" or "view-source" or "data")
            return uri.AbsoluteUri;

        if (!text.Contains(' '))
        {
            var isLocal = text.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
                       || text.StartsWith("127.0.0.1");
            var candidate = (isLocal ? "http://" : "https://") + text;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var guessed)
                && (isLocal || (guessed.Host.Contains('.') && !guessed.Host.EndsWith('.'))))
                return guessed.AbsoluteUri;
        }
        return string.Format(Settings.SearchUrl, Uri.EscapeDataString(text));
    }

    // ----- Address bar ---------------------------------------------------------------------

    private sealed record Suggestion(string Glyph, string Title, string Url);

    private void FocusAddressBar()
    {
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBox.SelectAll();

    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // First click selects everything (like every browser); later clicks place the caret.
        if (AddressBox.IsKeyboardFocusWithin) return;
        AddressBox.Focus();
        e.Handled = true;
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!SuggestionPopup.IsKeyboardFocusWithin && !SuggestionList.IsMouseOver) SuggestionPopup.IsOpen = false;
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingAddressText || !AddressBox.IsKeyboardFocused) return;
        var text = AddressBox.Text.Trim();
        if (text.Length == 0)
        {
            SuggestionPopup.IsOpen = false;
            return;
        }

        var items = new List<Suggestion>();
        var first = ResolveInput(text)!;
        var isSearch = first.StartsWith(string.Format(Settings.SearchUrl, ""), StringComparison.Ordinal);
        items.Add(isSearch ? new Suggestion("", $"Search for \"{text}\"", first) : new Suggestion("", text, first));
        items.AddRange(Bookmarks.Search(text, 3).Select(b => new Suggestion("", b.Title, b.Url)));
        items.AddRange(History.Search(text, 8).Select(h => new Suggestion("", h.Title, h.Url)));

        SuggestionList.ItemsSource = items.DistinctBy(s => s.Url).Take(8).ToList();
        SuggestionList.SelectedIndex = 0;
        SuggestionPopup.IsOpen = true;
    }

    private void AddressBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                var target = SuggestionPopup.IsOpen && SuggestionList.SelectedItem is Suggestion s ? s.Url : AddressBox.Text;
                SuggestionPopup.IsOpen = false;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) _ = OpenTabAsync(target);
                else NavigateActive(target);
                e.Handled = true;
                break;
            case Key.Down when SuggestionPopup.IsOpen:
                SuggestionList.SelectedIndex = Math.Min(SuggestionList.SelectedIndex + 1, SuggestionList.Items.Count - 1);
                e.Handled = true;
                break;
            case Key.Up when SuggestionPopup.IsOpen:
                SuggestionList.SelectedIndex = Math.Max(SuggestionList.SelectedIndex - 1, 0);
                e.Handled = true;
                break;
            case Key.Escape:
                if (SuggestionPopup.IsOpen) SuggestionPopup.IsOpen = false;
                else
                {
                    SetAddressText(Tabs.Active?.DisplayUrl ?? "");
                    Tabs.Active?.View?.Focus();
                }
                e.Handled = true;
                break;
        }
    }

    private void SuggestionList_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not Suggestion s) return;
        SuggestionPopup.IsOpen = false;
        NavigateActive(s.Url);
    }

    // ----- Toolbar ---------------------------------------------------------------------------

    private void Back_Click(object sender, RoutedEventArgs e) => Tabs.Active?.Core?.GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => Tabs.Active?.Core?.GoForward();
    private void Home_Click(object sender, RoutedEventArgs e) => NavigateActive(BrowserTab.NewTabUrl);
    private void NewTab_Click(object sender, RoutedEventArgs e) => _ = Tabs.OpenAsync(null);

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.Active is not { } tab) return;
        if (tab.IsLoading) tab.Core?.Stop();
        else Reload(tab, hard: false);
    }

    private static void Reload(BrowserTab tab, bool hard)
    {
        if (tab.Core is not { } core) return;
        if (hard) _ = core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        else core.Reload();
    }

    private void Star_Click(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ToggleBookmark()
    {
        if (Tabs.Active is { IsNewTabPage: false } tab && !string.IsNullOrEmpty(tab.Url))
            Bookmarks.Toggle(tab.Url, tab.Title);
    }

    private void Shield_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var toggle = new MenuItem { Header = AdBlocker.Enabled ? "Turn ad blocker off" : "Turn ad blocker on" };
        toggle.Click += (_, _) =>
        {
            AdBlocker.Enabled = !AdBlocker.Enabled;
            Settings.AdBlockEnabled = AdBlocker.Enabled;
            Settings.Save();
            UpdateNavState();
            Tabs.Active?.Core?.Reload();
        };
        menu.Items.Add(toggle);
        menu.Items.Add(new MenuItem { Header = $"{Tabs.Active?.BlockedCount ?? 0} blocked on this page", IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = $"{AdBlocker.TotalBlocked:N0} blocked this session", IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = $"{AdBlocker.RuleCount:N0} filter rules loaded", IsEnabled = false });
        var update = new MenuItem { Header = "Update filter lists now" };
        update.Click += async (_, _) => await AdBlocker.UpdateListsAsync();
        menu.Items.Add(update);
        ShowMenu(menu, ShieldButton);
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        void Add(string header, string gesture, Action action)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var core = Tabs.Active?.Core;
        Add("New tab", "Ctrl+T", () => _ = Tabs.OpenAsync(null));
        Add("Reopen closed tab", "Ctrl+Shift+T", Tabs.ReopenClosed);
        menu.Items.Add(new Separator());
        Add("History", "Ctrl+H", () => ToggleSidePanel("history"));
        Add("Bookmarks", "Ctrl+Shift+O", () => ToggleSidePanel("bookmarks"));
        Add("Downloads", "Ctrl+J", () => core?.OpenDefaultDownloadDialog());
        Add("GX Control", "", () => ToggleSidePanel("gx"));
        Add("Import from another browser...", "", () => FeatureRegistry.OpenSettings(this, "import"));
        menu.Items.Add(new Separator());
        Add("Zoom in", "Ctrl++", () => Zoom(+0.1));
        Add("Zoom out", "Ctrl+-", () => Zoom(-0.1));
        Add("Reset zoom", "Ctrl+0", () => Zoom(0));
        Add("Print...", "Ctrl+P", () => core?.ShowPrintUI());
        Add("Full screen", "F11", () => SetFullscreen(!_isFullscreen));
        menu.Items.Add(new Separator());
        Add("Developer tools", "F12", () => core?.OpenDevToolsWindow());
        Add("Browser task manager", "Shift+Esc", () => core?.OpenTaskManagerWindow());
        Add("Settings", "", () => FeatureRegistry.OpenSettings(this));
        ShowMenu(menu, MenuButton);
    }

    private static void ShowMenu(ContextMenu menu, FrameworkElement target)
    {
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Zoom(double delta)
    {
        if (Tabs.Active?.View is not { } view) return;
        view.ZoomFactor = delta == 0 ? 1 : Math.Clamp(view.ZoomFactor + delta, 0.25, 5);
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => FeatureRegistry.OpenSettings(this);

    // ----- Tab strip interactions -------------------------------------------------------------

    private void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab) Tabs.Close(tab);
    }

    private void TabItem_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.DataContext is BrowserTab tab)
        {
            Tabs.Close(tab);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            _dragStart = e.GetPosition(TabStrip);
        }
    }

    private void TabStrip_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(TabStrip) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is BrowserTab tab && !(e.OriginalSource is Button))
            DragDrop.DoDragDrop(TabStrip, tab, DragDropEffects.Move);
    }

    private void TabStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(BrowserTab)) is not BrowserTab dragged) return;
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as BrowserTab;
        var from = Tabs.Tabs.IndexOf(dragged);
        var to = target == null ? Tabs.Tabs.Count - 1 : Tabs.Tabs.IndexOf(target);
        if (from >= 0 && to >= 0 && from != to) Tabs.Tabs.Move(from, to);
        SyncSelection();
    }

    // ----- Sidebar --------------------------------------------------------------------------

    private sealed class SidebarEntry(SidebarItem item, Button button)
    {
        public SidebarItem Item { get; } = item;
        public Button Button { get; } = button;
        public FrameworkElement? Panel { get; set; }
    }

    private static readonly HashSet<string> BuiltInPanelIds = ["gx", "history", "bookmarks"];

    private void BuildSidebar()
    {
        AddRailItem(new("gx", "", "GX Control", () => new GxPanel(Tabs, Gx, Settings), 360));
        AddRailItem(new("history", "", "History", () => new HistoryPanel(this)));
        AddRailItem(new("bookmarks", "", "Bookmarks", () => new BookmarksPanel(this)));
        foreach (var item in FeatureRegistry.GetSidebarItems(this)) AddRailItem(item);
    }

    private void AddRailItem(SidebarItem item, FrameworkElement? cachedPanel = null)
    {
        var button = new Button { Style = (Style)FindResource("RailButton"), Content = item.Glyph, ToolTip = item.Tooltip };
        button.Click += (_, _) => ToggleSidePanel(item.Id);
        RailItems.Children.Add(button);
        _sidebar[item.Id] = new SidebarEntry(item, button) { Panel = cachedPanel };
        if (_openPanelId == item.Id) button.Tag = "active";
    }

    public void RefreshSidebar()
    {
        var items = FeatureRegistry.GetSidebarItems(this).ToList();
        var keep = items.Select(i => i.Id).ToHashSet();
        var survivingPanels = new Dictionary<string, FrameworkElement?>();

        foreach (var (id, entry) in _sidebar.Where(p => !BuiltInPanelIds.Contains(p.Key)).ToList())
        {
            RailItems.Children.Remove(entry.Button);
            _sidebar.Remove(id);
            if (keep.Contains(id))
            {
                survivingPanels[id] = entry.Panel;
                continue;
            }
            if (_openPanelId == id) CloseSidePanelCore(entry);
            (entry.Panel as IDisposable)?.Dispose();
        }

        foreach (var item in items) AddRailItem(item, survivingPanels.GetValueOrDefault(item.Id));
    }

    public void RefreshChrome() => UpdateNavState();

    public void ToggleSidePanel(string id)
    {
        var reopen = _openPanelId != id;
        CloseSidePanel();
        if (!reopen || !_sidebar.TryGetValue(id, out var entry)) return;

        entry.Panel ??= entry.Item.CreatePanel();
        SidePanelContent.Content = entry.Panel;
        SidePanelTitle.Text = entry.Item.Tooltip;
        SidePanel.Visibility = Visibility.Visible;
        SidePanelColumn.Width = new GridLength(entry.Item.PanelWidth);
        entry.Button.Tag = "active";
        _openPanelId = id;
        (entry.Panel as ISidePanelLifecycle)?.OnShown();
    }

    private void CloseSidePanel() =>
        CloseSidePanelCore(_openPanelId != null ? _sidebar.GetValueOrDefault(_openPanelId) : null);

    private void CloseSidePanelCore(SidebarEntry? entry)
    {
        if (entry != null)
        {
            entry.Button.Tag = null;
            (entry.Panel as ISidePanelLifecycle)?.OnHidden();
        }
        _openPanelId = null;
        SidePanelContent.Content = null;
        SidePanel.Visibility = Visibility.Collapsed;
        SidePanelColumn.Width = new GridLength(0);
    }

    private void CloseSidePanel_Click(object sender, RoutedEventArgs e) => CloseSidePanel();

    // ----- Window chrome & fullscreen ----------------------------------------------------------

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateWindowFrame()
    {
        // A maximized WindowChrome window overhangs the screen by the resize border; pad it back in.
        RootBorder.Margin = WindowState == WindowState.Maximized && !_isFullscreen ? MaximizedOverhang() : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    /// <summary>Resize frame + padded border, converted from physical pixels at this window's DPI to DIPs.</summary>
    private Thickness MaximizedOverhang()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var physicalDpi = (uint)Math.Round(96 * dpi.DpiScaleX);
        var px = GetSystemMetricsForDpi(SmCxSizeFrame, physicalDpi) + GetSystemMetricsForDpi(SmCxPaddedBorder, physicalDpi);
        return new Thickness(px / dpi.DpiScaleX);
    }

    private const int SmCxSizeFrame = 32;
    private const int SmCxPaddedBorder = 92;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    private void SetFullscreen(bool on)
    {
        if (on == _isFullscreen) return;
        _isFullscreen = on;
        if (on)
        {
            _preFullscreenState = WindowState;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal; // re-maximizing with no style covers the taskbar
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _preFullscreenState;
        }
        TabRow.Height = on ? new GridLength(0) : new GridLength(40);
        NavRow.Height = on ? new GridLength(0) : new GridLength(44);
        RailColumn.Width = on ? new GridLength(0) : new GridLength(52);
        if (on) CloseSidePanel();
        UpdateWindowFrame();
    }

    // ----- Keyboard shortcuts ----------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Tabs == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        var shift = mods.HasFlag(ModifierKeys.Shift);
        var alt = mods.HasFlag(ModifierKeys.Alt);
        var tab = Tabs.Active;

        switch (key)
        {
            case Key.T when ctrl && shift: Tabs.ReopenClosed(); break;
            case Key.T when ctrl: _ = Tabs.OpenAsync(null); break;
            case Key.W or Key.F4 when ctrl: if (tab != null) Tabs.Close(tab); break;
            case Key.L when ctrl: FocusAddressBar(); break;
            case Key.F6: FocusAddressBar(); break;
            case Key.Tab when ctrl: Tabs.ActivateRelative(shift ? -1 : 1); break;
            case >= Key.D1 and <= Key.D8 when ctrl:
                var index = key - Key.D1;
                if (index < Tabs.Tabs.Count) Tabs.Activate(Tabs.Tabs[index]);
                break;
            case Key.D9 when ctrl: if (Tabs.Tabs.Count > 0) Tabs.Activate(Tabs.Tabs[^1]); break;
            case Key.F5 when tab != null: Reload(tab, hard: ctrl || shift); break;
            case Key.R when ctrl && tab != null: Reload(tab, hard: shift); break;
            case Key.Left when alt: tab?.Core?.GoBack(); break;
            case Key.Right when alt: tab?.Core?.GoForward(); break;
            case Key.D when ctrl: ToggleBookmark(); break;
            case Key.H when ctrl: ToggleSidePanel("history"); break;
            case Key.O when ctrl && shift: ToggleSidePanel("bookmarks"); break;
            case Key.J when ctrl: tab?.Core?.OpenDefaultDownloadDialog(); break;
            case Key.Escape when shift: tab?.Core?.OpenTaskManagerWindow(); break;
            case Key.F11: SetFullscreen(!_isFullscreen); break;
            case Key.Escape when _isFullscreen && tab?.Core?.ContainsFullScreenElement != true: SetFullscreen(false); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Tabs != null)
        {
            Settings.SavedTabs = Tabs.Tabs
                .Select(t => t.PendingUrl ?? t.Url)
                .Where(u => !string.IsNullOrEmpty(u) && !BrowserTab.IsNewTab(u))
                .ToList();
        }
        Settings.Save();
        History.Flush();
        Gx?.Monitor.Stop();
        _cpuLimiter.Dispose();
    }
}
