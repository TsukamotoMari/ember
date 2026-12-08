using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Ember.Core;
using Ember.Gx;

namespace Ember.UI;

public partial class GxPanel : UserControl, ISidePanelLifecycle
{
    private readonly TabManager _tabs;
    private readonly GxController _gx;
    private readonly EmberSettings _settings;
    private readonly DispatcherTimer _applyDebounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _loading = true;

    public GxPanel(TabManager tabs, GxController gx, EmberSettings settings)
    {
        InitializeComponent();
        _tabs = tabs;
        _gx = gx;
        _settings = settings;

        RamToggle.IsChecked = settings.RamLimitEnabled;
        RamSlider.Value = settings.RamLimitMb;
        RamHardToggle.IsChecked = settings.RamHardLimit;
        CpuToggle.IsChecked = settings.CpuLimitEnabled;
        CpuSlider.Value = settings.CpuLimitPercent;
        NetToggle.IsChecked = settings.NetLimitEnabled;
        NetSlider.Value = Math.Log2(Math.Max(64, settings.NetLimitKBps));
        SleepSlider.Value = settings.TabSleepMinutes;
        _loading = false;

        foreach (var toggle in new[] { RamToggle, RamHardToggle, CpuToggle, NetToggle })
            toggle.Click += (_, _) => OnChanged();
        foreach (var slider in new[] { RamSlider, CpuSlider, NetSlider, SleepSlider })
            slider.ValueChanged += (_, _) => OnChanged();

        _applyDebounce.Tick += async (_, _) =>
        {
            _applyDebounce.Stop();
            await _gx.ApplySettingsAsync();
            RefreshStatus();
        };
        UpdateLabels();
        RefreshStatus();
    }

    public void OnShown()
    {
        _gx.Monitor.Sampled += OnSampled;
        RefreshStatus();
    }

    public void OnHidden() => _gx.Monitor.Sampled -= OnSampled;

    private void OnSampled(object? sender, EventArgs e) => RefreshStatus();

    private void OnChanged()
    {
        if (_loading) return;
        _settings.RamLimitEnabled = RamToggle.IsChecked == true;
        _settings.RamLimitMb = (int)RamSlider.Value;
        _settings.RamHardLimit = RamHardToggle.IsChecked == true;
        _settings.CpuLimitEnabled = CpuToggle.IsChecked == true;
        _settings.CpuLimitPercent = (int)CpuSlider.Value;
        _settings.NetLimitEnabled = NetToggle.IsChecked == true;
        _settings.NetLimitKBps = (int)Math.Round(Math.Pow(2, NetSlider.Value));
        _settings.TabSleepMinutes = (int)SleepSlider.Value;
        UpdateLabels();
        // Sliders fire continuously while dragging; apply once the user settles.
        _applyDebounce.Stop();
        _applyDebounce.Start();
    }

    private void UpdateLabels()
    {
        RamLimitLabel.Text = $"{RamSlider.Value / 1024:0.##} GB";
        CpuLimitLabel.Text = $"{CpuSlider.Value:0}%";
        var kbps = Math.Pow(2, NetSlider.Value);
        NetLimitLabel.Text = kbps >= 1024 ? $"{kbps / 1024:0.#} MB/s" : $"{kbps:0} KB/s";
        SleepLabel.Text = SleepSlider.Value == 0 ? "Never" : $"{SleepSlider.Value:0} min";
    }

    private void RefreshStatus()
    {
        var monitor = _gx.Monitor;
        RamText.Text = $"{monitor.TotalMemoryMb:N0} MB";
        RamBar.Value = _settings.RamLimitEnabled
            ? Math.Min(100, monitor.TotalMemoryMb / _settings.RamLimitMb * 100)
            : 0;
        CpuText.Text = $"{monitor.TotalCpuPercent:0.#}%";
        CpuBar.Value = Math.Min(100, monitor.TotalCpuPercent);

        var covered = _gx.Cpu.CountInJob(monitor.ProcessIds);
        CpuStatus.Text = _gx.Cpu.IsAvailable
            ? $"{_gx.Cpu.Status}. {covered} of {monitor.ProcessCount} browser processes covered."
            : _gx.Cpu.Status;

        HotTabs.ItemsSource = _tabs.Tabs.OrderByDescending(t => t.MemoryMb).ThenByDescending(t => t.CpuPercent).ToList();
    }

    private void SleepTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BrowserTab tab) _ = _tabs.SleepAsync(tab);
    }

    private void KillTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BrowserTab tab) return;
        _tabs.Close(tab);
        RefreshStatus();
    }
}
