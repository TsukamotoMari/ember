using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Settings;

/// <summary>Site permissions page: what sites have been allowed or blocked.</summary>
public partial class SettingsWindow
{
    private static readonly string[] PermissionChoices = ["Allow", "Block", "Ask"];

    private async Task LoadPermissionsAsync()
    {
        if (Profile is not { } profile)
        {
            PermissionStatus.Text = "Open a tab first, then come back here.";
            return;
        }
        try
        {
            var settings = await profile.GetNonDefaultPermissionSettingsAsync();
            PermissionList.Children.Clear();
            foreach (var site in settings.GroupBy(s => s.PermissionOrigin).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                PermissionList.Children.Add(SiteCard(profile, site.Key, site.ToList()));
            PermissionStatus.Text = settings.Count == 0 ? "No site has been given or refused anything yet." : "";
        }
        catch (Exception ex) when (IsExtensionError(ex))
        {
            PermissionStatus.Text = "Couldn't read permissions: " + ex.Message;
        }
    }

    private FrameworkElement SiteCard(CoreWebView2Profile profile, string origin, List<CoreWebView2PermissionSetting> settings)
    {
        var rows = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var reset = new Button { Style = (Style)FindResource("GhostButton"), Content = "Reset", ToolTip = "Forget every choice for this site" };
        System.Windows.Automation.AutomationProperties.SetName(reset, "Reset " + origin);
        DockPanel.SetDock(reset, Dock.Right);
        reset.Click += async (_, _) =>
        {
            reset.IsEnabled = false;
            foreach (var setting in settings)
                await SetPermissionAsync(profile, setting.PermissionKind, origin, CoreWebView2PermissionState.Default);
            await LoadPermissionsAsync();
        };
        header.Children.Add(reset);
        header.Children.Add(new TextBlock
        {
            Text = origin.TrimEnd('/'),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        rows.Children.Add(header);

        foreach (var setting in settings.OrderBy(s => PermissionName(s.PermissionKind)))
        {
            var kind = setting.PermissionKind;
            var box = new ComboBox
            {
                ItemsSource = PermissionChoices,
                SelectedIndex = setting.PermissionState switch
                {
                    CoreWebView2PermissionState.Allow => 0,
                    CoreWebView2PermissionState.Deny => 1,
                    _ => 2,
                },
                Width = 100,
            };
            System.Windows.Automation.AutomationProperties.SetName(box, $"{PermissionName(kind)} for {origin}");
            box.SelectionChanged += async (_, _) => await SetPermissionAsync(profile, kind, origin, box.SelectedIndex switch
            {
                0 => CoreWebView2PermissionState.Allow,
                1 => CoreWebView2PermissionState.Deny,
                _ => CoreWebView2PermissionState.Default,
            });

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = PermissionName(kind), VerticalAlignment = VerticalAlignment.Center });
            rows.Children.Add(row);
        }

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = rows,
        };
        card.SetResourceReference(Border.BackgroundProperty, "Ember.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Ember.Border");
        return card;
    }

    private async Task SetPermissionAsync(CoreWebView2Profile profile, CoreWebView2PermissionKind kind, string origin, CoreWebView2PermissionState state)
    {
        try
        {
            await profile.SetPermissionStateAsync(kind, origin, state);
        }
        catch (Exception ex) when (IsExtensionError(ex))
        {
            PermissionStatus.Text = "Couldn't change that permission: " + ex.Message;
        }
    }

    private static string PermissionName(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Geolocation => "Location",
        CoreWebView2PermissionKind.OtherSensors => "Motion and other sensors",
        CoreWebView2PermissionKind.ClipboardRead => "Read the clipboard",
        // "MultipleAutomaticDownloads" -> "Multiple automatic downloads"
        _ => Regex.Replace(kind.ToString(), "(?<=[a-z])[A-Z]", m => " " + char.ToLowerInvariant(m.Value[0])),
    };
}
