using System.Diagnostics;
using System.IO;
using System.Windows;
using Ember.Services;
using Microsoft.Win32;

namespace Ember.Core;

/// <summary>
/// "Ember.exe --uninstall", run from Apps &amp; features. Removes what Ember.Setup added (shortcuts, the
/// uninstall entry, the default-browser registration) and then the program folder. Browsing data is
/// only deleted if the user says so.
/// </summary>
public static class Uninstaller
{
    public static void Run()
    {
        if (MessageBox.Show("Uninstall Ember?", "Ember", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        while (OtherEmberProcesses() > 0)
        {
            if (MessageBox.Show("Ember is still running. Close all Ember windows, then press OK.", "Ember",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;
        }

        var removeData = MessageBox.Show(
            "Also delete your browsing data (bookmarks, history, settings, cookies and saved logins)?\n\nChoose No to keep it for a later reinstall.",
            "Ember", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        TryStep("default browser", DefaultBrowser.Unregister);
        TryStep("shortcuts", () =>
        {
            File.Delete(InstallInfo.StartMenuShortcut);
            File.Delete(InstallInfo.DesktopShortcut);
        });
        TryStep("uninstall entry", () => Registry.CurrentUser.DeleteSubKeyTree(InstallInfo.UninstallKey, throwOnMissingSubKey: false));
        // Only the default data folder: EMBER_HOME could point anywhere.
        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstallInfo.AppName);
        if (removeData && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Paths.Root)), defaultRoot, StringComparison.OrdinalIgnoreCase))
            TryStep("browsing data", () => DeleteLater(defaultRoot));

        var programDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (programDir != null && InstallInfo.IsSafeToDelete(programDir)) DeleteLater(programDir);
        else Log.Warn("Uninstall: not removing the program folder (not the installed copy)");

        MessageBox.Show("Ember has been uninstalled.", "Ember", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static int OtherEmberProcesses()
    {
        var count = 0;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallInfo.ExeName)))
        {
            using (process)
                if (process.Id != Environment.ProcessId) count++;
        }
        return count;
    }

    /// <summary>A running exe can't delete its own folder: a hidden cmd waits for us to exit, then removes it.</summary>
    private static void DeleteLater(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (full.Contains('"') || full.Length < 10) return; // never hand a suspicious path to rmdir
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/d /c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"{full}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(), // not inside the folder being deleted
        });
    }

    private static void TryStep(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn($"Uninstall: couldn't remove {what}", ex);
        }
    }
}
