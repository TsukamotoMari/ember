using System.Collections.Specialized;
using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ember.Core;
using Ember.Features;
using Ember.Gx;
using Ember.Services;
using Microsoft.Web.WebView2.Core;

namespace Ember.UI;

public partial class MainWindow : Window, IBrowserHost, ISessionWindow
{
    public static readonly DependencyProperty TabWidthProperty =
        DependencyProperty.Register(nameof(TabWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(220.0));

    private readonly Dictionary<string, SidebarEntry> _sidebar = new();
    private readonly string? _startupUrl;
    private readonly SavedWindow? _restore;
    private string? _openPanelId;
    private bool _syncingSelection;
    private bool _settingAddressText;
    private bool _isFullscreen;
    private WindowState _preFullscreenState;
    private Point _dragStart;

    /// <param name="restore">A window from the saved session: its tabs and position. Ignored for private windows.</param>
    public MainWindow(bool isPrivate = false, string? startupUrl = null, SavedWindow? restore = null)
    {
        IsPrivate = isPrivate;
        _startupUrl = startupUrl;
        _restore = isPrivate ? null : restore;
        InitializeComponent();
        if (isPrivate) ApplyPrivateLook();
        if (_restore != null) ApplySavedBounds(_restore);
        Loaded += async (_, _) => await InitializeBrowserAsync();
        StateChanged += (_, _) => UpdateWindowFrame();
        StateChanged += (_, _) => UpdateActiveViewVisibility();
        SizeChanged += (_, _) => UpdateTabWidth();
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
        Updater.ReadyChanged += ShowUpdateButton;
        Closed += (_, _) => Updater.ReadyChanged -= ShowUpdateButton;
        ShowUpdateButton();
    }

    private void ShowUpdateButton()
    {
        if (Updater.Ready is not { } update) return;
        UpdateButton.Visibility = Visibility.Visible;
        UpdateButton.ToolTip = $"Restart Ember to install version {update.Version}";
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (Updater.Ready is not { } update) return;
        var windows = Application.Current.Windows.OfType<MainWindow>().ToList();
        var downloads = windows.Any(w => w.Tabs?.HasKeptAliveTabs == true);
        var text = $"Restart Ember now to update to version {update.Version}? Your windows and tabs will reopen."
                   + (downloads ? "\n\nDownloads in progress will be canceled." : "");
        if (MessageBox.Show(this, text, "Ember", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        try
        {
            Updater.Apply(update);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Error("Starting the update failed", ex);
            MessageBox.Show(this, "The update couldn't be started. Try again later.", "Ember", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SessionStore.Freeze(); // every window comes back after the update
        Application.Current.Shutdown();
    }

    private async void CheckForUpdates()
    {
        var message = await Updater.RunCheckAsync(Settings, manual: true);
        MessageBox.Show(this, message, "Ember", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public double TabWidth
    {
        get => (double)GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
    }

    // IBrowserHost
    public Window Window => this;
    public bool IsPrivate { get; }
    public CoreWebView2Environment WebEnvironment { get; private set; } = null!;
    public EmberSettings Settings => EmberSettings.Current;
    public TabManager Tabs { get; private set; } = null!;
    public HistoryService History => BrowserCore.History;
    public BookmarkService Bookmarks => BrowserCore.Bookmarks;
    public AdBlocker AdBlocker => BrowserCore.AdBlocker;
    public GxController Gx { get; private set; } = null!;

    private async Task InitializeBrowserAsync()
    {
        try
        {
            WebEnvironment = await BrowserCore.GetEnvironmentAsync();
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            Log.Error("WebView2 runtime not found", ex);
            MessageBox.Show("Ember needs the Microsoft Edge WebView2 Runtime.\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                "Ember", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        Tabs = new TabManager(TabHost, WebEnvironment, IsPrivate);
        TabStrip.ItemsSource = Tabs.Tabs;
        Tabs.Tabs.CollectionChanged += OnTabsCollectionChanged;
        Tabs.GroupsChanged += (_, _) =>
        {
            UpdateTabWidth();
            if (!IsPrivate) SessionStore.MarkDirty();
        };
        Tabs.ActiveChanged += (_, tab) => OnActiveChanged(tab);
        Tabs.CoreCreated += (_, tab) => OnCoreCreated(tab);
        Tabs.PageVisited += (_, tab) =>
        {
            if (!IsPrivate) History.Add(tab.Url, tab.Title);
        };
        Tabs.FullScreenChanged += (_, tab) =>
        {
            if (tab == Tabs.Active) SetFullscreen(tab.Core?.ContainsFullScreenElement == true);
        };
        Bookmarks.Changed += (_, _) => UpdateNavState();

        Gx = new GxController(Tabs, WebEnvironment, BrowserCore.Cpu, Settings);
        Gx.Start();

        BuildSidebar();
        FeatureRegistry.Initialize(this);
        await RestoreTabsAsync();
    }

    private async Task RestoreTabsAsync()
    {
        if (_restore != null)
        {
            // Restored tabs start unloaded and only load when first activated: fast startup, low RAM.
            var restored = new List<BrowserTab>();
            for (var i = 0; i < _restore.Tabs.Count; i++)
                restored.Add(Tabs.AddUnloaded(_restore.Tabs[i], pinned: i < _restore.PinnedCount));
            for (var g = 0; g < _restore.Groups.Count; g++)
            {
                var members = restored.Where((_, i) => i < _restore.TabGroups.Count && _restore.TabGroups[i] == g);
                var saved = _restore.Groups[g];
                Tabs.CreateGroup(members, saved.Name, saved.Color, saved.Collapsed);
            }
        }
        if (_startupUrl != null && ResolveInput(_startupUrl) is { } startUrl) await Tabs.OpenAsync(startUrl);
        else if (Tabs.Tabs.Count == 0) await Tabs.OpenAsync(null);
        else Tabs.Activate(Tabs.Tabs[Math.Clamp(_restore?.ActiveIndex ?? 0, 0, Tabs.Tabs.Count - 1)]);

        if (IsPrivate) return;
        SessionStore.Register(this);
        LocationChanged += (_, _) => SessionStore.MarkDirty();
        SizeChanged += (_, _) => SessionStore.MarkDirty();
        StateChanged += (_, _) => SessionStore.MarkDirty();
    }

    /// <summary>
    /// A minimized window still has a "visible" WebView, so pages (videos, animations, the video wallpaper,
    /// timers) keep running at full speed. Hiding the active view tells Chromium the page is hidden, like
    /// Chrome does for minimized windows; restoring shows it again.
    /// </summary>
    private void UpdateActiveViewVisibility()
    {
        if (Tabs?.Active?.View is not { } view) return;
        if (WindowState == WindowState.Minimized) view.Visibility = Visibility.Hidden;
        else if (view.Visibility != Visibility.Visible)
        {
            view.Visibility = Visibility.Visible;
            view.Focus();
        }
    }

    /// <summary>Puts the window where it was, unless that spot is no longer on any screen.</summary>
    private void ApplySavedBounds(SavedWindow saved)
    {
        if (!saved.HasBounds) return;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var bounds = new Rect(saved.Left!.Value, saved.Top!.Value, saved.Width, saved.Height);
        var visible = Rect.Intersect(screen, bounds);
        if (visible.IsEmpty || visible.Width < 100 || visible.Height < 50) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = Math.Min(saved.Width, screen.Width);
        Height = Math.Min(saved.Height, screen.Height);
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>ISessionWindow: this window's tabs and position for session.json.</summary>
    public SavedWindow Capture()
    {
        var saved = new SavedWindow();
        if (Tabs != null)
        {
            // Pinned tabs are first in the strip, so they're first in the saved list.
            var groupIndex = new Dictionary<TabGroup, int>();
            foreach (var tab in Tabs.Tabs)
            {
                var url = tab.PendingUrl ?? tab.Url;
                if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTab(url)) continue;
                if (tab == Tabs.Active) saved.ActiveIndex = saved.Tabs.Count;
                saved.Tabs.Add(url);
                if (tab.IsPinned) saved.PinnedCount++;
                var g = -1;
                if (tab.Group is { } group && !groupIndex.TryGetValue(group, out g))
                {
                    g = groupIndex[group] = saved.Groups.Count;
                    saved.Groups.Add(new SavedGroup { Name = group.Name, Color = group.Color, Collapsed = group.IsCollapsed });
                }
                saved.TabGroups.Add(g);
            }
            if (saved.TabGroups.All(g => g < 0)) saved.TabGroups.Clear(); // keep session.json lean without groups
        }
        var bounds = WindowState == WindowState.Normal && !_isFullscreen ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
        {
            saved.Left = bounds.Left;
            saved.Top = bounds.Top;
            saved.Width = bounds.Width;
            saved.Height = bounds.Height;
        }
        saved.Maximized = WindowState == WindowState.Maximized || (_isFullscreen && _preFullscreenState == WindowState.Maximized);
        return saved;
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (BrowserTab tab in e.OldItems) tab.PropertyChanged -= OnTabPropertyChanged;
        if (e.NewItems != null)
            foreach (BrowserTab tab in e.NewItems) tab.PropertyChanged += OnTabPropertyChanged;
        UpdateTabWidth();
        SyncSelection();
        if (!IsPrivate) SessionStore.MarkDirty();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var tab = (BrowserTab)sender!;
        if (e.PropertyName == nameof(BrowserTab.Title) && !IsPrivate) History.UpdateTitle(tab.Url, tab.Title);
        if (e.PropertyName == nameof(BrowserTab.IsPinned)) UpdateTabWidth();
        if (!IsPrivate && e.PropertyName is nameof(BrowserTab.Url) or nameof(BrowserTab.IsPinned) or nameof(BrowserTab.IsActive))
            SessionStore.MarkDirty();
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
        ScrollActiveTabIntoView();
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

    private const double MinTabWidth = 96;  // below this titles are unreadable: scroll instead
    private const double MaxTabWidth = 240;
    private const double PinnedTabWidth = 40;

    private void UpdateTabWidth()
    {
        if (Tabs == null) return;
        // Caption buttons (3 x 46), new-tab button and margins take the rest.
        var available = Math.Max(0, TabStripArea.ActualWidth - 3 * 46 - 60);
        var pinned = Tabs.Tabs.Count(t => t.IsPinned);
        var unpinned = Math.Max(1, Tabs.Tabs.Count(t => !t.IsPinned && !t.IsInCollapsedGroup));
        // Group chips: padding + margins + roughly 7 px per character of the name (capped like the chip's MaxWidth).
        var chips = Tabs.Groups.Sum(g => 28 + Math.Min(140, g.Name.Length * 7.0));
        TabWidth = Math.Clamp((available - chips - pinned * (PinnedTabWidth + 2)) / unpinned - 2, MinTabWidth, MaxTabWidth);
        TabScroller.MaxWidth = available;
    }

    private void TabScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>Scrolls the strip so the active tab is visible (after layout, since it may have just been added).</summary>
    private void ScrollActiveTabIntoView() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Tabs?.Active is { } tab && TabStrip.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement item)
                item.BringIntoView();
        });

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

        var suffix = IsPrivate ? "Ember (Private)" : "Ember";
        Title = tab == null ? suffix : $"{tab.Title} - {suffix}";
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

    public string? ResolveInput(string input) => AddressInput.Resolve(input, Settings.SearchUrl);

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
        Add("New window", "Ctrl+N", () => ((App)Application.Current).OpenWindow(isPrivate: false));
        Add("New private window", "Ctrl+Shift+N", OpenPrivateWindow);
        Add("Reopen closed tab", "Ctrl+Shift+T", Tabs.ReopenClosed);
        menu.Items.Add(new Separator());
        Add("History", "Ctrl+H", () => ToggleSidePanel("history"));
        Add("Bookmarks", "Ctrl+Shift+O", () => ToggleSidePanel("bookmarks"));
        Add("Downloads", "Ctrl+J", ShowDownloads);
        Add("GX Control", "", () => ToggleSidePanel("gx"));
        Add("Import from another browser...", "", () => FeatureRegistry.OpenSettings(this, "import"));
        menu.Items.Add(new Separator());
        Add("Zoom in", "Ctrl++", () => Zoom(+0.1));
        Add("Zoom out", "Ctrl+-", () => Zoom(-0.1));
        Add("Reset zoom", "Ctrl+0", () => Zoom(0));
        Add("Find in page...", "Ctrl+F", FindInPage);
        Add("Print...", "Ctrl+P", () => core?.ShowPrintUI());
        Add("Full screen", "F11", () => SetFullscreen(!_isFullscreen));
        menu.Items.Add(new Separator());
        Add("Developer tools", "F12", () => core?.OpenDevToolsWindow());
        Add("Browser task manager", "Shift+Esc", () => core?.OpenTaskManagerWindow());
        Add("Check for updates", "", CheckForUpdates);
        Add("Settings", "", () => FeatureRegistry.OpenSettings(this));
        ShowMenu(menu, MenuButton);
    }

    /// <summary>The Downloads side panel when the feature provides one, otherwise Edge's built-in flyout.</summary>
    private void ShowDownloads()
    {
        if (_sidebar.ContainsKey("downloads")) ToggleSidePanel("downloads");
        else Tabs.Active?.Core?.OpenDefaultDownloadDialog();
    }

    // ----- Tab groups ------------------------------------------------------------------------

    private static string GroupLabel(TabGroup group) =>
        group.Name.Length > 0 ? group.Name : TabGroup.Palette.FirstOrDefault(p => p.Hex == group.Color).Name + " group";

    private static Border Swatch(string color, double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
        Background = (Brush)new BrushConverter().ConvertFromString(color)!,
    };

    /// <summary>The group chip the click landed on, if any (it sits inside the tab's ListBoxItem).</summary>
    private static FrameworkElement? FindChip(DependencyObject? element)
    {
        for (var current = element; current is not null and not ListBoxItem; current = VisualTreeHelper.GetParent(current))
            if (current is Border { Name: "Chip" } chip) return chip;
        return null;
    }

    private void GroupChip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Handled so the ListBoxItem doesn't select (activate) the tab, which would expand the group again.
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is BrowserTab { Group: { } group }) group.IsCollapsed = !group.IsCollapsed;
    }

    private void ShowGroupMenu(TabGroup group, FrameworkElement chip)
    {
        var menu = new ContextMenu();
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Name and color...", () => EditGroup(group));
        Add(group.IsCollapsed ? "Expand group" : "Collapse group", () => group.IsCollapsed = !group.IsCollapsed);
        Add("New tab in group", () =>
        {
            var last = Tabs.Tabs.LastOrDefault(t => t.Group == group);
            _ = Tabs.OpenAsync(null, index: last == null ? -1 : Tabs.Tabs.IndexOf(last) + 1, group: group);
        });
        menu.Items.Add(new Separator());
        Add("Ungroup", () => Tabs.Ungroup(group));
        Add("Close group", () => Tabs.CloseGroup(group));
        menu.PlacementTarget = chip;
        menu.IsOpen = true;
    }

    /// <summary>Small editor under the group's chip: name (Enter/Esc) and color swatches. Changes apply live.</summary>
    private void EditGroup(TabGroup group)
    {
        // The chip may have just been created: find it after layout.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var first = Tabs.Tabs.FirstOrDefault(t => t.Group == group);
            if (first == null || TabStrip.ItemContainerGenerator.ContainerFromItem(first) is not ListBoxItem container) return;
            container.ApplyTemplate();
            var anchor = container.Template.FindName("Chip", container) as FrameworkElement ?? container;

            var original = group.Name;
            var box = new TextBox { Text = group.Name, Width = 200, Style = (Style)FindResource("EmberTextBox") };
            System.Windows.Automation.AutomationProperties.SetName(box, "Group name");
            var colors = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Width = 200 };
            foreach (var (name, hex) in TabGroup.Palette)
            {
                var swatch = new Button
                {
                    Style = (Style)FindResource("IconButton"), Width = 22, Height = 22, Margin = new Thickness(0, 0, 0, 0),
                    Content = Swatch(hex, 14), ToolTip = name,
                };
                System.Windows.Automation.AutomationProperties.SetName(swatch, name);
                swatch.Click += (_, _) => group.Color = hex;
                colors.Children.Add(swatch);
            }
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "Name this group", Margin = new Thickness(0, 0, 0, 6), Foreground = (Brush)FindResource("Ember.TextDim") });
            panel.Children.Add(box);
            panel.Children.Add(colors);
            var border = new Border
            {
                Padding = new Thickness(12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = panel,
            };
            border.SetResourceReference(Border.BackgroundProperty, "Ember.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Ember.Border");
            var popup = new Popup
            {
                PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 6,
                StaysOpen = false, AllowsTransparency = true, Child = border,
            };
            box.TextChanged += (_, _) => group.Name = box.Text.Trim();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) group.Name = original;
                if (e.Key is Key.Enter or Key.Escape)
                {
                    popup.IsOpen = false;
                    e.Handled = true;
                }
            };
            popup.IsOpen = true;
            box.Focus();
            box.SelectAll();
        });
    }

    /// <summary>
    /// Opens WebView2's find bar. Handled by the shell so it also works when focus is in the
    /// address bar or a side panel, where the page never sees the keystroke.
    /// </summary>
    private async void FindInPage()
    {
        var tab = Tabs.Active;
        if (tab?.Core is not { } core || tab.View == null) return;
        try
        {
            tab.View.Focus();
            var options = WebEnvironment.CreateFindOptions();
            options.FindTerm = "";
            options.SuppressDefaultFindDialog = false;
            options.ShouldHighlightAllMatches = true;
            await core.Find.StartAsync(options);
        }
        catch (Exception ex)
        {
            Log.Error("Find in page failed", ex);
        }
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

    private void MuteTabButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab { Core: { } core }) core.IsMuted = !core.IsMuted;
    }

    private void TabItem_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BrowserTab tab) return;
        e.Handled = true;
        if (FindChip(e.OriginalSource as DependencyObject) is { } chip && tab.Group is { } chipGroup)
        {
            ShowGroupMenu(chipGroup, chip);
            return;
        }
        var menu = new ContextMenu();
        void Add(string header, string gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var index = Tabs.Tabs.IndexOf(tab);
        var hasUnpinnedOthers = Tabs.Tabs.Any(t => t != tab && !t.IsPinned);
        Add("New tab to the right", "", () => _ = Tabs.OpenAsync(null, index: index + 1, group: tab.Group));
        menu.Items.Add(new Separator());
        if (tab.Group == null)
        {
            Add("Add tab to new group", "", () => EditGroup(Tabs.CreateGroup([tab])), enabled: !tab.IsPinned);
            if (Tabs.Groups.Count > 0 && !tab.IsPinned)
            {
                var into = new MenuItem { Header = "Add tab to group" };
                foreach (var group in Tabs.Groups)
                {
                    var item = new MenuItem { Header = GroupLabel(group), Icon = Swatch(group.Color, 10) };
                    item.Click += (_, _) => Tabs.AddToGroup(tab, group);
                    into.Items.Add(item);
                }
                menu.Items.Add(into);
            }
        }
        else Add("Remove from group", "", () => Tabs.RemoveFromGroup(tab));
        menu.Items.Add(new Separator());
        Add("Reload", "F5", () =>
        {
            if (tab.Core != null) Reload(tab, hard: false);
            else Tabs.Activate(tab); // unloaded: activating loads it
        });
        Add("Duplicate", "", () => _ = Tabs.DuplicateAsync(tab));
        Add(tab.IsPinned ? "Unpin" : "Pin", "", () => Tabs.SetPinned(tab, !tab.IsPinned));
        Add(tab.IsMuted ? "Unmute tab" : "Mute tab", "", () =>
        {
            if (tab.Core != null) tab.Core.IsMuted = !tab.Core.IsMuted;
        }, enabled: tab.Core != null);
        Add(Bookmarks.IsBookmarked(tab.Url) ? "Remove bookmark" : "Bookmark tab", "", () => Bookmarks.Toggle(tab.Url, tab.Title),
            enabled: !tab.IsNewTabPage && !string.IsNullOrEmpty(tab.Url));
        menu.Items.Add(new Separator());
        Add("Close", "Ctrl+W", () => Tabs.Close(tab));
        Add("Close other tabs", "", () => Tabs.CloseOthers(tab), enabled: hasUnpinnedOthers);
        Add("Close tabs to the right", "", () => Tabs.CloseToTheRight(tab),
            enabled: Tabs.Tabs.Skip(index + 1).Any(t => !t.IsPinned));
        Add("Reopen closed tab", "Ctrl+Shift+T", Tabs.ReopenClosed);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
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
        if (e.OriginalSource is DependencyObject source && !IsInsideButton(source)
            && (source as FrameworkElement)?.DataContext is BrowserTab tab)
            DragDrop.DoDragDrop(TabStrip, tab, DragDropEffects.Move);
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button) return true;
            if (current is ListBoxItem) return false;
        }
        return false;
    }

    private void TabStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(BrowserTab)) is not BrowserTab dragged) return;
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as BrowserTab;
        if (target != null && target.IsPinned != dragged.IsPinned) return; // pinned tabs stay in their own block
        var to = target == null ? Tabs.Tabs.Count - 1 : Tabs.Tabs.IndexOf(target);
        Tabs.MoveTab(dragged, to); // also joins/leaves groups based on where it lands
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
        var button = new Button { Style = (Style)FindResource("RailButton"), ToolTip = item.Tooltip };
        button.Click += (_, _) => ToggleSidePanel(item.Id);
        RailItems.Children.Add(button);
        _sidebar[item.Id] = new SidebarEntry(item, button) { Panel = cachedPanel };
        if (_openPanelId == item.Id) button.Tag = "active";
        UpdateRailButtonContent(item.Id);
    }

    // Badge state lives outside SidebarEntry so it survives RefreshSidebar and can be set before the item exists.
    private readonly Dictionary<string, (string? Badge, double? Progress)> _railBadges = new();

    public void SetRailBadge(string id, string? badge, double? progress)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetRailBadge(id, badge, progress));
            return;
        }
        if (badge is { Length: > 3 }) badge = badge[..3];
        if (progress is { } p) progress = double.IsFinite(p) ? Math.Clamp(p, 0, 1) : null;
        if (string.IsNullOrEmpty(badge) && progress == null) _railBadges.Remove(id);
        else _railBadges[id] = (string.IsNullOrEmpty(badge) ? null : badge, progress);
        UpdateRailButtonContent(id);
    }

    /// <summary>Glyph plus optional corner badge and bottom progress bar, all inside the 38px icon square.</summary>
    private void UpdateRailButtonContent(string id)
    {
        if (!_sidebar.TryGetValue(id, out var entry)) return;
        var glyph = entry.Item.Glyph;
        if (!_railBadges.TryGetValue(id, out var state))
        {
            entry.Button.Content = glyph;
            return;
        }

        var grid = new Grid { Width = 38, Height = 38 };
        grid.Children.Add(new TextBlock { Text = glyph, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (state.Badge != null)
        {
            var badge = new Border
            {
                MinWidth = 15, Height = 15, CornerRadius = new CornerRadius(7.5), Padding = new Thickness(3, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 1, 0),
                Child = new TextBlock
                {
                    Text = state.Badge, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
                    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            badge.SetResourceReference(Border.BackgroundProperty, "Ember.Accent");
            grid.Children.Add(badge);
        }
        if (state.Progress is { } progress)
        {
            var track = new Border { Height = 3, Width = 26, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            track.SetResourceReference(Border.BackgroundProperty, "Ember.Border");
            var fill = new Border { Width = 26 * progress, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
            fill.SetResourceReference(Border.BackgroundProperty, "Ember.Accent");
            track.Child = fill;
            grid.Children.Add(track);
        }
        entry.Button.Content = grid;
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
            case Key.N when ctrl && shift: OpenPrivateWindow(); break;
            case Key.N when ctrl: ((App)Application.Current).OpenWindow(isPrivate: false); break;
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
            case Key.J when ctrl: ShowDownloads(); break;
            case Key.F when ctrl: FindInPage(); break;
            case Key.Escape when shift: tab?.Core?.OpenTaskManagerWindow(); break;
            case Key.F11: SetFullscreen(!_isFullscreen); break;
            case Key.Escape when _isFullscreen && tab?.Core?.ContainsFullScreenElement != true: SetFullscreen(false); break;
            default: return;
        }
        e.Handled = true;
    }

    private static void OpenPrivateWindow() => ((App)Application.Current).OpenWindow(isPrivate: true);

    /// <summary>Private windows get a purple logo and a "Private" badge so they're never mistaken for normal ones.</summary>
    private void ApplyPrivateLook()
    {
        var purple = new SolidColorBrush(Color.FromRgb(0x8B, 0x5C, 0xF6));
        Logo.Background = purple;
        Logo.ToolTip = "Private window: no history, cookies or cache are kept after it closes";
        PrivateBadge.Background = purple;
        PrivateBadge.Visibility = Visibility.Visible;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Downloads run inside this window's WebViews, so closing it cancels them.
        if (Tabs?.HasKeptAliveTabs == true &&
            MessageBox.Show(this, "Downloads are still in progress. Closing this window will cancel them.\n\nClose anyway?",
                "Ember", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        if (Tabs != null && !IsPrivate) SessionStore.WindowClosing(this);
        Settings.Save();
        History.Flush();
        Gx?.Monitor.Stop();
    }
}
