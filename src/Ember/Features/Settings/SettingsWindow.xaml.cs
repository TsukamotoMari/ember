using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Ember.Core;
using Ember.Features.Ai;
using Ember.Features.NewTab;
using Ember.Features.Sidebar;
using Ember.Features.Sounds;
using Ember.Features.Theming;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Ember.Features.Settings;

/// <summary>The settings window. Changes apply and save immediately; there is no OK/Cancel.</summary>
public partial class SettingsWindow : Window
{
    private static readonly SearchEngine Custom = new("Custom", "");
    /// <summary>Components the WebView2 runtime ships with; removing them would break PDF viewing and clipboard access.</summary>
    private static readonly string[] BuiltInExtensions =
        ["mhjfbmdgcfjbbpaeojofohoefgiehjai", "dgiklkfkllikcanfonkcabmbdfmgleag"];
    private static SettingsWindow? _open;

    private readonly IBrowserHost _host;
    private readonly EmberSettings _settings;
    private readonly DispatcherTimer _sliderSave;
    private bool _loading = true;

    /// <param name="page">Navigation label to show, e.g. "AI" or "import" (any case; unknown means General).
    /// Null keeps the current page.</param>
    public static void Open(IBrowserHost host, string? page = null)
    {
        // The window is tied to the browser window it was opened from.
        if (_open != null && _open._host != host)
        {
            page ??= (_open.Nav.SelectedItem as ListBoxItem)?.Content as string;
            _open.Close();
        }
        if (_open == null)
        {
            _open = new SettingsWindow(host) { Owner = host.Window };
            var opened = _open;
            opened.Closed += (_, _) =>
            {
                if (_open == opened) _open = null;
            };
            _open.Show();
        }
        if (page != null) _open.Select(page);
        if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        _open.Activate();
    }

    private SettingsWindow(IBrowserHost host)
    {
        _host = host;
        _settings = host.Settings;
        InitializeComponent();

        _sliderSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _sliderSave.Tick += (_, _) => CommitSliders();
        Closing += (_, _) =>
        {
            if (_sliderSave.IsEnabled) CommitSliders();
        };

        LoadGeneral();
        LoadAppearance();
        LoadSounds();
        LoadSidebarApps();
        LoadAi();
        LoadImport();
        LoadDefaultBrowser();
        LoadPanic();
        Panic.PanicButton.Attach(this, host);
        Nav.SelectedIndex = 0;
        _loading = false;

        PreviewKeyDown += (_, e) =>
        {
            // Not while importing: closing cancels it.
            if (e.Key == Key.Escape && _import == null
                && !EngineBox.IsDropDownOpen && !ModelBox.IsDropDownOpen && !RangeBox.IsDropDownOpen) Close();
        };
    }

    private void Select(string page)
    {
        Nav.SelectedItem = Nav.Items.Cast<ListBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Content, page, StringComparison.OrdinalIgnoreCase))
            ?? Nav.Items[0];
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem { Content: string name }) return;
        if (_host.IsPrivate && name is "Extensions" or "Site permissions" or "Import" or "Clear browsing data")
        {
            PrivateTitle.Text = name;
            name = "Private";
        }
        foreach (FrameworkElement page in Pages.Children)
            page.Visibility = (string)page.Tag == name ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
        if (name == "Extensions") _ = LoadExtensionsAsync();
        if (name == "Import") DetectImportSources();
        if (name == "Site permissions") _ = LoadPermissionsAsync();
    }

    /// <summary>Wires a switch to a setting.</summary>
    private void Bind(CheckBox box, bool value, Action<bool> apply)
    {
        box.IsChecked = value;
        void Changed(object s, RoutedEventArgs e)
        {
            apply(box.IsChecked == true);
            _settings.Save();
        }
        box.Checked += Changed;
        box.Unchecked += Changed;
    }

    // ----- General ------------------------------------------------------------------------------

    private void LoadGeneral()
    {
        var engines = SearchEngines.All.Append(Custom).ToList();
        EngineBox.ItemsSource = engines;
        EngineBox.SelectedItem = engines.FirstOrDefault(e => e.Url == _settings.SearchUrl) ?? Custom;
        EngineUrl.Text = _settings.SearchUrl;
        CustomEngine.Visibility = ReferenceEquals(EngineBox.SelectedItem, Custom) ? Visibility.Visible : Visibility.Collapsed;
        EngineBox.SelectionChanged += (_, _) =>
        {
            var engine = (SearchEngine)EngineBox.SelectedItem;
            CustomEngine.Visibility = engine == Custom ? Visibility.Visible : Visibility.Collapsed;
            if (engine == Custom) return;
            _settings.SearchUrl = engine.Url;
            EngineUrl.Text = engine.Url;
            _settings.Save();
            NewTabBridge.Refresh();
        };

        Bind(RestoreToggle, _settings.RestoreTabsOnStartup, on => _settings.RestoreTabsOnStartup = on);
        // The shield button can change this too, so read the live value.
        Bind(AdBlockToggle, _host.AdBlocker.Enabled, on =>
        {
            foreach (var host in FeatureHosts.All) host.AdBlocker.Enabled = on;
            _settings.AdBlockEnabled = on;
            FeatureHosts.RefreshChrome();
        });
        Activated += (_, _) => AdBlockToggle.IsChecked = _host.AdBlocker.Enabled;
    }

    private void SaveEngine_Click(object sender, RoutedEventArgs e)
    {
        var url = EngineUrl.Text.Trim();
        if (!IsSearchTemplate(url))
        {
            EngineHint.Text = "That needs to be an http(s) address containing {0}.";
            return;
        }
        _settings.SearchUrl = url;
        _settings.Save();
        EngineHint.Text = "Saved.";
        NewTabBridge.Refresh();
    }

    private static bool IsSearchTemplate(string template)
    {
        if (!template.Contains("{0}")) return false;
        try
        {
            return Uri.TryCreate(string.Format(template, "test"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        }
        catch (FormatException)
        {
            return false; // stray braces would crash the address bar
        }
    }

    // ----- Appearance ---------------------------------------------------------------------------

    private void LoadAppearance()
    {
        foreach (var preset in ThemeService.Presets)
        {
            ThemeService.TryParse(preset.Hex, out var color);
            var button = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 38,
                Height = 38,
                ToolTip = preset.Name,
                Tag = preset.Hex,
                Content = new Grid
                {
                    Children =
                    {
                        new Ellipse { Width = 30, Height = 30, StrokeThickness = 2 },
                        new Ellipse { Width = 22, Height = 22, Fill = new SolidColorBrush(color) },
                    },
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(button, preset.Name);
            button.Click += (_, _) => SetAccent(preset.Hex);
            Swatches.Children.Add(button);
        }
        HexBox.Text = ThemeService.CurrentHex;
        MarkSwatch();

        UpdateWallpaperStatus();
        DimSlider.Value = _settings.WallpaperDimPercent;
        DimLabel.Text = $"{DimSlider.Value:0}%";
        DimSlider.ValueChanged += (_, _) =>
        {
            DimLabel.Text = $"{DimSlider.Value:0}%";
            QueueSliderSave();
        };

        void Section(CheckBox box, bool value, Action<bool> apply) => Bind(box, value, on =>
        {
            apply(on);
            NewTabBridge.Refresh();
        });
        Section(DialToggle, _settings.NewTabShowSpeedDial, on => _settings.NewTabShowSpeedDial = on);
        Section(NewsToggle, _settings.NewTabShowNews, on => _settings.NewTabShowNews = on);
        Section(FreeToggle, _settings.NewTabShowFreeGames, on => _settings.NewTabShowFreeGames = on);
        Section(DealsToggle, _settings.NewTabShowDeals, on => _settings.NewTabShowDeals = on);
    }

    private void SetAccent(string hex)
    {
        ThemeService.ApplyAndSave(_settings, hex);
        HexBox.Text = ThemeService.CurrentHex;
        MarkSwatch();
        FeatureHosts.RefreshChrome();
    }

    private void MarkSwatch()
    {
        foreach (Button button in Swatches.Children)
        {
            var ring = (Ellipse)((Grid)button.Content).Children[0];
            if (string.Equals((string)button.Tag, ThemeService.CurrentHex, StringComparison.OrdinalIgnoreCase))
                ring.SetResourceReference(Shape.StrokeProperty, "Ember.Text");
            else
                ring.Stroke = Brushes.Transparent;
        }
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var valid = ThemeService.TryParse(HexBox.Text, out var color);
        HexApply.IsEnabled = valid;
        HexApply.Opacity = valid ? 1 : 0.4;
        if (valid) HexPreview.Background = new SolidColorBrush(color);
    }

    private void HexApply_Click(object sender, RoutedEventArgs e) => SetAccent(HexBox.Text);

    private async void ChooseWallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = WallpaperStore.FileFilter, Title = "Choose a wallpaper" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await WallpaperStore.SetAsync(_settings, dialog.FileName);
            UpdateWallpaperStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WallpaperStatus.Text = "Couldn't use that image: " + ex.Message;
        }
    }

    private async void RemoveWallpaper_Click(object sender, RoutedEventArgs e)
    {
        await WallpaperStore.ClearAsync(_settings);
        UpdateWallpaperStatus();
    }

    private void UpdateWallpaperStatus()
    {
        var has = WallpaperStore.UrlFor(_settings) != null;
        RemoveWallpaper.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        WallpaperStatus.Text = has ? "Your image is shown on the new tab page." : "No wallpaper set.";
    }

    // ----- Sounds -------------------------------------------------------------------------------

    private void LoadSounds()
    {
        Bind(UiSoundToggle, _settings.UiSoundsEnabled, on => _settings.UiSoundsEnabled = on);
        Bind(TypingToggle, _settings.TypingSoundsEnabled, on =>
        {
            _settings.TypingSoundsEnabled = on;
            SoundService.RefreshTypingScripts();
        });
        VolumeSlider.Value = _settings.SoundVolume;
        VolumeLabel.Text = $"{VolumeSlider.Value:0}%";
        VolumeSlider.ValueChanged += (_, _) =>
        {
            VolumeLabel.Text = $"{VolumeSlider.Value:0}%";
            QueueSliderSave();
        };
    }

    private void TestSound_Click(object sender, RoutedEventArgs e) =>
        // After the button's own click sound, so the preview isn't cut off by it.
        Dispatcher.BeginInvoke(() => SoundService.PlayAlways(UiSound.TabOpen), DispatcherPriority.Background);

    private void QueueSliderSave()
    {
        if (_loading) return;
        _sliderSave.Stop();
        _sliderSave.Start();
    }

    private void CommitSliders()
    {
        _sliderSave.Stop();
        var dimChanged = _settings.WallpaperDimPercent != (int)DimSlider.Value;
        _settings.WallpaperDimPercent = (int)DimSlider.Value;
        _settings.SoundVolume = (int)VolumeSlider.Value;
        _settings.Save();
        if (dimChanged) NewTabBridge.Refresh();
    }

    // ----- Sidebar apps -------------------------------------------------------------------------

    private void LoadSidebarApps()
    {
        foreach (var app in WebAppCatalog.All)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = new TextBlock { Text = app.Glyph, Width = 28, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Ember.IconFont");
            label.Children.Add(glyph);
            label.Children.Add(new TextBlock { Text = app.Name });

            var box = new CheckBox { Style = (Style)FindResource("Row"), Content = label };
            System.Windows.Automation.AutomationProperties.SetName(box, app.Name);
            Bind(box, _settings.SidebarApps.Contains(app.Id), on =>
            {
                _settings.SidebarApps.Remove(app.Id);
                if (on) _settings.SidebarApps.Add(app.Id);
                FeatureHosts.RefreshSidebars();
            });
            AppList.Children.Add(box);
        }
        Bind(SuspendToggle, _settings.SuspendSidebarApps, on => _settings.SuspendSidebarApps = on);
    }

    // ----- AI -----------------------------------------------------------------------------------

    private void LoadAi()
    {
        ModelBox.ItemsSource = ClaudeClient.Models;
        ModelBox.SelectedItem = ClaudeClient.Resolve(_settings.AiModel);
        ModelBox.SelectionChanged += (_, _) =>
        {
            _settings.AiModel = ((ClaudeModel)ModelBox.SelectedItem).Id;
            _settings.Save();
        };
        UpdateKeyStatus();
    }

    private void UpdateKeyStatus()
    {
        var has = ApiKeyStore.HasKey(_settings);
        RemoveKey.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        KeyStatus.Text = has ? "A key is saved. Enter a new one to replace it." : "No key saved.";
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0) return;
        if (!key.StartsWith("sk-ant-", StringComparison.Ordinal) || key.Any(c => c is <= ' ' or > '~'))
        {
            KeyStatus.Text = "That doesn't look like an Anthropic API key (they start with sk-ant-).";
            return;
        }
        ApiKeyStore.Save(_settings, key);
        KeyBox.Clear();
        UpdateKeyStatus();
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        ApiKeyStore.Clear(_settings);
        KeyBox.Clear();
        UpdateKeyStatus();
    }

    private void OpenConsole_Click(object sender, RoutedEventArgs e)
    {
        _ = _host.OpenTabAsync("https://platform.claude.com/settings/keys");
        _host.Window.Activate();
    }

    // ----- Extensions ---------------------------------------------------------------------------

    private CoreWebView2Profile? Profile =>
        (_host.Tabs.Active?.Core ?? _host.Tabs.Tabs.Select(t => t.Core).FirstOrDefault(c => c != null))?.Profile;

    /// <summary>WebView2 raises a range of exception types for bad manifests and closed tabs.</summary>
    private static bool IsExtensionError(Exception ex) =>
        ex is COMException or ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException;

    private async Task LoadExtensionsAsync()
    {
        if (Profile is not { } profile)
        {
            ExtensionStatus.Text = "Open a tab first, then come back here.";
            return;
        }
        try
        {
            var extensions = (await profile.GetBrowserExtensionsAsync())
                .Where(x => !BuiltInExtensions.Contains(x.Id))
                .ToList();
            ExtensionList.Children.Clear();
            foreach (var extension in extensions.OrderBy(x => x.Name)) ExtensionList.Children.Add(ExtensionRow(extension));
            ExtensionStatus.Text = extensions.Count == 0 ? "No extensions installed." : "";
        }
        catch (Exception ex) when (IsExtensionError(ex))
        {
            ExtensionStatus.Text = "Couldn't list extensions: " + ex.Message;
        }
    }

    private FrameworkElement ExtensionRow(CoreWebView2BrowserExtension extension)
    {
        var toggle = new CheckBox
        {
            Style = (Style)FindResource("ToggleSwitch"),
            Content = new TextBlock { Text = extension.Name, TextTrimming = TextTrimming.CharacterEllipsis },
            IsChecked = extension.IsEnabled,
            ToolTip = extension.Id,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.Click += async (_, _) =>
        {
            try
            {
                await extension.EnableAsync(toggle.IsChecked == true);
            }
            catch (Exception ex) when (IsExtensionError(ex))
            {
                ExtensionStatus.Text = "Couldn't change that extension: " + ex.Message;
                await LoadExtensionsAsync();
            }
        };

        var remove = new Button { Style = (Style)FindResource("GhostButton"), Content = "Remove", Margin = new Thickness(12, 0, 0, 0) };
        remove.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, $"Remove “{extension.Name}”?", "Ember", MessageBoxButton.YesNo, MessageBoxImage.Question)
                != MessageBoxResult.Yes) return;
            try
            {
                await extension.RemoveAsync();
            }
            catch (Exception ex) when (IsExtensionError(ex))
            {
                ExtensionStatus.Text = "Couldn't remove that extension: " + ex.Message;
            }
            await LoadExtensionsAsync();
        };

        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        row.Children.Add(toggle);
        return row;
    }

    private async void LoadExtension_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select the unpacked extension folder" };
        if (dialog.ShowDialog(this) != true) return;
        if (Profile is not { } profile) return;
        var folder = dialog.FolderName;
        if (!await Task.Run(() => File.Exists(System.IO.Path.Combine(folder, "manifest.json"))))
        {
            ExtensionStatus.Text = "That folder has no manifest.json.";
            return;
        }
        try
        {
            await profile.AddBrowserExtensionAsync(folder);
            await LoadExtensionsAsync();
        }
        catch (Exception ex) when (IsExtensionError(ex))
        {
            ExtensionStatus.Text = "Couldn't load that extension: " + ex.Message;
        }
    }

    // ----- Clear browsing data ------------------------------------------------------------------

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        var history = ClearHistory.IsChecked == true;
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (history) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (ClearCache.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (ClearCookies.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage;
        if (ClearDownloads.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;
        if (ClearAutofill.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave;
        if (kinds == 0)
        {
            ClearStatus.Text = "Nothing selected.";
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
        ClearStatus.Text = "Clearing…";
        try
        {
            if (span is { } range) await profile.ClearBrowsingDataAsync(kinds, DateTime.Now - range, DateTime.Now);
            else await profile.ClearBrowsingDataAsync(kinds);

            if (ClearDownloads.IsChecked == true)
                Downloads.DownloadStore.For(_host).ClearFinished(span is { } age ? DateTime.UtcNow - age : null);

            if (history)
            {
                if (span is { } r)
                {
                    var since = DateTime.UtcNow - r;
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
            ClearStatus.Text = "Done.";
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

    // ----- Dark title bar -----------------------------------------------------------------------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int immersiveDarkMode = 20;
        var on = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, immersiveDarkMode, ref on, sizeof(int));
    }
}
