using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ember.Core;

namespace Ember.Setup;

public static class Program
{
    /// <summary>"--silent": install without UI (used by updates), exit code 0 on success.</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var silent = args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        if (!silent) return app.Run(new SetupWindow());

        using var payload = Installer.OpenPayload();
        if (payload == null) return 2;
        try
        {
            Installer.Install(payload, InstallInfo.InstallDir, desktopShortcut: false, _ => { });
            return 0;
        }
        catch (Exception ex) when (ex is InstallException or IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }
}

/// <summary>One small dark window: where it goes, two options, Install.</summary>
public sealed class SetupWindow : Window
{
    private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x12));
    private static readonly Brush Surface = new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x1D));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xF1));
    private static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x99));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x2E));

    private readonly CheckBox _desktop = new() { Content = "Create a desktop shortcut", Foreground = Text, Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _launch = new() { Content = "Open Ember when done", IsChecked = true, Foreground = Text, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock _status = new() { Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 4, IsIndeterminate = true, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0), Foreground = Accent, Background = Surface, BorderThickness = new Thickness(0) };
    private readonly Button _install;
    private readonly Button _cancel;

    public SetupWindow()
    {
        Title = "Install Ember";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg;
        Foreground = Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        _install = MakeButton("Install", primary: true);
        _cancel = MakeButton("Cancel", primary: false);
        _install.IsDefault = true;
        _cancel.IsCancel = true;
        _install.Click += async (_, _) => await InstallAsync();
        _cancel.Click += (_, _) => Close();

        var dir = InstallInfo.InstallDir;
        var exists = File.Exists(Path.Combine(dir, InstallInfo.ExeName));
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = exists ? "Update Ember" : "Install Ember", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBlock
        {
            Text = $"Ember will be installed for your account only (no admin needed) in:\n{dir}\n\nYour bookmarks, history and settings are kept when you update.",
            Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(_desktop);
        panel.Children.Add(_launch);
        panel.Children.Add(_progress);
        panel.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(_cancel);
        buttons.Children.Add(_install);
        panel.Children.Add(buttons);
        Content = panel;

        if (Installer.OpenPayload() is not { } probe)
        {
            _status.Text = "This installer was built without Ember inside it. Build it with tools/build-setup.ps1.";
            _install.IsEnabled = false;
        }
        else probe.Dispose();
    }

    private static Button MakeButton(string text, bool primary) => new()
    {
        Content = text,
        MinWidth = 96,
        Height = 32,
        Margin = new Thickness(8, 0, 0, 0),
        Foreground = primary ? Brushes.White : Text,
        Background = primary ? Accent : Surface,
        BorderThickness = new Thickness(0),
        Cursor = System.Windows.Input.Cursors.Hand,
    };

    private async Task InstallAsync()
    {
        _install.IsEnabled = _cancel.IsEnabled = _desktop.IsEnabled = _launch.IsEnabled = false;
        _progress.Visibility = Visibility.Visible;
        var desktop = _desktop.IsChecked == true;
        try
        {
            var exe = await Task.Run(() =>
            {
                using var payload = Installer.OpenPayload() ?? throw new InstallException("The installer is damaged. Download it again.");
                return Installer.Install(payload, InstallInfo.InstallDir, desktop, s => Dispatcher.Invoke(() => _status.Text = s));
            });
            if (_launch.IsChecked == true) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            Close();
        }
        catch (Exception ex) when (ex is InstallException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _progress.Visibility = Visibility.Collapsed;
            _status.Foreground = Accent;
            _status.Text = ex is InstallException ? ex.Message : "Installation failed: " + ex.Message;
            _install.Content = "Try again";
            _install.IsEnabled = _cancel.IsEnabled = _desktop.IsEnabled = _launch.IsEnabled = true;
        }
    }
}
