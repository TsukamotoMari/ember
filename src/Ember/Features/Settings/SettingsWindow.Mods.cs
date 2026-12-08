using System.Windows;
using System.Windows.Controls;
using Ember.Features.Mods;

namespace Ember.Features.Settings;

/// <summary>Mods page: built-in presets and the user's own CSS per site.</summary>
public partial class SettingsWindow
{
    private const int MaxCssLength = 100_000;

    /// <summary>The mod being edited; null while creating a new one.</summary>
    private UserMod? _editing;

    private void LoadMods()
    {
        foreach (var preset in ModCatalog.Presets)
        {
            var toggle = ModToggle(preset.Name, preset.Description, _settings.EnabledModPresets.Contains(preset.Id), on =>
            {
                _settings.EnabledModPresets.Remove(preset.Id);
                if (on) _settings.EnabledModPresets.Add(preset.Id);
                SaveMods();
            });
            var copy = RowButton("Edit a copy", $"Edit a copy of {preset.Name}");
            copy.Click += (_, _) => OpenEditor(null, preset.Name + " (copy)", preset.Sites, preset.Css);
            PresetList.Children.Add(ModRow(toggle, copy));
        }
        ShowUserMods();
    }

    private void ShowUserMods()
    {
        UserModList.Children.Clear();
        foreach (var mod in _settings.UserMods.ToList())
        {
            var sites = mod.Sites.Count == 0 ? "Every site" : string.Join(", ", mod.Sites);
            var toggle = ModToggle(mod.Name, sites, mod.Enabled, on =>
            {
                mod.Enabled = on;
                SaveMods();
            });
            var edit = RowButton("Edit", "Edit " + mod.Name);
            edit.Click += (_, _) => OpenEditor(mod, mod.Name, mod.Sites, mod.Css);
            var armed = false;
            var delete = RowButton("Delete", "Delete " + mod.Name);
            delete.Click += (_, _) =>
            {
                if (!armed)
                {
                    armed = true;
                    delete.Content = "Really delete?";
                    return;
                }
                _settings.UserMods.Remove(mod);
                if (_editing == mod) CloseEditor();
                SaveMods();
                ShowUserMods();
            };
            UserModList.Children.Add(ModRow(toggle, edit, delete));
        }
        NoMods.Visibility = _settings.UserMods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private CheckBox ModToggle(string name, string detail, bool value, Action<bool> apply)
    {
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = detail, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Ember.TextDim");
        label.Children.Add(sub);
        var box = new CheckBox { Style = (Style)FindResource("ToggleSwitch"), Content = label, IsChecked = value };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.Checked += (_, _) => apply(true);
        box.Unchecked += (_, _) => apply(false);
        return box;
    }

    private Button RowButton(string text, string name)
    {
        var button = new Button { Style = (Style)FindResource("GhostButton"), Content = text, Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    private static FrameworkElement ModRow(CheckBox toggle, params Button[] buttons)
    {
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        foreach (var button in buttons.AsEnumerable().Reverse())
        {
            DockPanel.SetDock(button, Dock.Right);
            button.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(button);
        }
        row.Children.Add(toggle);
        return row;
    }

    private void SaveMods()
    {
        _settings.Save();
        PageScripts.RefreshAll();
        ModStatus.Text = "Saved. Reload open pages to see the change.";
    }

    private void NewMod_Click(object sender, RoutedEventArgs e) => OpenEditor(null, "", [], "");

    private void OpenEditor(UserMod? mod, string name, IEnumerable<string> sites, string css)
    {
        _editing = mod;
        ModName.Text = name;
        ModSites.Text = string.Join(", ", sites);
        ModCss.Text = css;
        EditorHint.Text = "Leave sites empty for every site. example.com includes its subdomains.";
        ModEditor.Visibility = Visibility.Visible;
        ModStatus.Text = "";
        ModName.Focus();
        ModEditor.BringIntoView();
    }

    private void CloseEditor()
    {
        _editing = null;
        ModEditor.Visibility = Visibility.Collapsed;
    }

    private void CancelMod_Click(object sender, RoutedEventArgs e) => CloseEditor();

    private void SaveMod_Click(object sender, RoutedEventArgs e)
    {
        var name = ModName.Text.Trim();
        var sites = HostPattern.ParseList(ModSites.Text, out var rejected);
        var problem = name.Length == 0 ? "Give the mod a name."
            : rejected.Count > 0 ? $"Not a site name: {string.Join(", ", rejected.Take(3))}"
            : string.IsNullOrWhiteSpace(ModCss.Text) ? "Add some CSS."
            : ModCss.Text.Length > MaxCssLength ? "That's too much CSS for one mod."
            : null;
        if (problem != null)
        {
            EditorHint.Text = problem;
            return;
        }

        var mod = _editing;
        if (mod == null) _settings.UserMods.Add(mod = new UserMod());
        mod.Name = name;
        mod.Sites = sites.Contains("*") ? [] : sites;
        mod.Css = ModCss.Text;
        CloseEditor();
        SaveMods();
        ShowUserMods();
    }
}
