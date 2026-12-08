using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using Ember.Features.Panic;
using Ember.Services;

namespace Ember.Features.Settings;

/// <summary>General page: default browser and panic button.</summary>
public partial class SettingsWindow
{
    private void LoadDefaultBrowser()
    {
        UpdateDefaultStatus();
        // The choice is made in Windows Settings, so check again when the user comes back.
        Activated += (_, _) => UpdateDefaultStatus();
    }

    private void UpdateDefaultStatus()
    {
        try
        {
            var isDefault = DefaultBrowser.IsDefault;
            DefaultStatus.Text = isDefault ? "Default: Ember opens your web links." : "Not default.";
            MakeDefault.Visibility = DefaultHint.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            DefaultStatus.Text = "Couldn't check the default browser: " + ex.Message;
        }
    }

    private void MakeDefault_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            DefaultBrowser.Register();
            DefaultBrowser.OpenWindowsDefaultAppsSettings();
        }
        catch (Exception ex) when (IsRegistryError(ex) || ex is Win32Exception)
        {
            DefaultStatus.Text = "Couldn't set that up: " + ex.Message;
        }
    }

    private static bool IsRegistryError(Exception ex) =>
        ex is SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException;

    private void LoadPanic()
    {
        Bind(PanicToggle, _settings.PanicEnabled, on =>
        {
            _settings.PanicEnabled = on;
            UpdatePanic();
        });
        PanicKeyBox.ItemsSource = PanicButton.Keys;
        PanicKeyBox.SelectedItem = PanicButton.Keys.Contains(_settings.PanicKey) ? _settings.PanicKey : "F9";
        PanicKeyBox.SelectionChanged += (_, _) =>
        {
            _settings.PanicKey = (string)PanicKeyBox.SelectedItem;
            _settings.Save();
            UpdatePanic();
        };
        PanicUrl.Text = _settings.PanicSafeUrl;
        UpdatePanic();
    }

    private void UpdatePanic()
    {
        PanicOptions.Visibility = _settings.PanicEnabled ? Visibility.Visible : Visibility.Collapsed;
        var key = _settings.PanicKey;
        PanicHint.Text = $"{key} mutes every tab and minimizes Ember"
            + (_settings.PanicSafeUrl.Length > 0 ? ", except this window, which switches to the page above" : "")
            + $". Shift+{key} turns the sound back on. Leave the page empty to just minimize.";
    }

    private void SavePanicUrl_Click(object sender, RoutedEventArgs e)
    {
        var text = PanicUrl.Text.Trim();
        var url = PanicButton.SafeUrl(text);
        if (text.Length > 0 && url == null)
        {
            PanicHint.Text = "That doesn't look like a web address.";
            return;
        }
        _settings.PanicSafeUrl = PanicUrl.Text = url ?? "";
        _settings.Save();
        UpdatePanic();
    }
}
