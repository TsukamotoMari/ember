using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ember.Features.NewTab;
using Ember.Services.Import;

namespace Ember.Features.Settings;

/// <summary>The Import page: bring bookmarks and history over from another browser.</summary>
public partial class SettingsWindow
{
    /// <summary>Non-null while an import is running.</summary>
    private CancellationTokenSource? _import;

    private void LoadImport() => Closing += (_, _) => _import?.Cancel();

    /// <summary>Runs each time the page is shown, so a browser installed meanwhile appears.</summary>
    private void DetectImportSources()
    {
        if (_import != null) return; // keep the running import's view as it is

        var sources = BrowserImporter.DetectSources();
        var wanted = (SourceList.SelectedItem as ListBoxItem)?.Tag is ImportSource current
            ? current.Id
            : _settings.ImportLastSource;

        SourceList.Items.Clear();
        foreach (var source in sources)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = source.Browser, FontWeight = FontWeights.SemiBold });
            var profile = new TextBlock { Text = source.Profile, Margin = new Thickness(10, 0, 0, 0) };
            profile.SetResourceReference(TextBlock.ForegroundProperty, "Ember.TextDim");
            label.Children.Add(profile);

            var item = new ListBoxItem { Content = label, Tag = source, ToolTip = source.ProfilePath };
            AutomationProperties.SetName(item, source.DisplayName);
            SourceList.Items.Add(item);
            if (source.Id == wanted) SourceList.SelectedItem = item;
        }
        if (SourceList.SelectedItem == null && SourceList.Items.Count > 0) SourceList.SelectedIndex = 0;

        ImportEmpty.Visibility = sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ImportForm.Visibility = sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (sources.Count == 0)
        {
            ImportStatus.Text = "";
            ImportWarnings.Children.Clear();
        }
        UpdateImportButton();
    }

    private void ImportChoice_Changed(object sender, RoutedEventArgs e) => UpdateImportButton();

    private void UpdateImportButton()
    {
        // The checkboxes raise Checked while the XAML is still loading.
        if (ImportButton == null) return;
        var ready = _import == null
            && SourceList.SelectedItem != null
            && (ImportBookmarks.IsChecked == true || ImportHistory.IsChecked == true);
        ImportButton.IsEnabled = ready;
        ImportButton.Opacity = ready ? 1 : 0.4;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_import != null || (SourceList.SelectedItem as ListBoxItem)?.Tag is not ImportSource source) return;
        var options = new ImportOptions(ImportBookmarks.IsChecked == true, ImportHistory.IsChecked == true);

        _settings.ImportLastSource = source.Id;
        _settings.Save();

        var run = _import = new CancellationTokenSource();
        SetImportRunning(true);
        ImportStatus.Text = $"Importing from {source.DisplayName}…";
        ImportWarnings.Children.Clear();

        void Progress(string message) => Dispatcher.BeginInvoke(() =>
        {
            // A late message must not overwrite the summary.
            if (_import == run && !run.IsCancellationRequested) ImportStatus.Text = message;
        });

        try
        {
            var result = await BrowserImporter.ImportAsync(_host, source, options, Progress, run.Token);
            ShowImportResult(source, options, result);
        }
        catch (OperationCanceledException)
        {
            ImportStatus.Text = "Import cancelled.";
        }
        catch (Exception ex)
        {
            // The importer reports bad files as warnings; this keeps an unexpected fault from ending the browser.
            ImportStatus.Text = "The import failed: " + ex.Message;
        }
        finally
        {
            _import = null;
            run.Dispose();
            SetImportRunning(false);
            // Even a cancelled or failed run may have added something.
            _host.RefreshChrome();
            NewTabBridge.Refresh();
        }
    }

    private void ImportCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_import == null) return;
        _import.Cancel();
        ImportCancel.IsEnabled = false;
        ImportStatus.Text = "Cancelling…";
    }

    private void SetImportRunning(bool running)
    {
        ImportChoices.IsEnabled = !running;
        ImportChoices.Opacity = running ? 0.5 : 1;
        ImportBusy.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ImportCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ImportCancel.IsEnabled = running;
        UpdateImportButton();
    }

    private void ShowImportResult(ImportSource source, ImportOptions options, ImportResult result)
    {
        var lines = new List<string> { $"Finished importing from {source.DisplayName}." };
        if (options.Bookmarks)
            lines.Add($"Bookmarks: {result.BookmarksAdded:N0} added, {result.BookmarksAlreadyPresent:N0} already present.");
        if (options.History)
            lines.Add($"History: {result.HistoryAdded:N0} added, {result.HistoryMerged:N0} merged.");
        ImportStatus.Text = string.Join(Environment.NewLine, lines);

        foreach (var warning in result.Warnings)
        {
            var text = new TextBlock { Text = "⚠ " + warning, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Ember.Accent");
            ImportWarnings.Children.Add(text);
        }
    }
}
