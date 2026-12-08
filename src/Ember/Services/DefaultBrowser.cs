using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ember.Services;

/// <summary>
/// Registers Ember with Windows as a browser (per user, no admin) so it appears in Default apps.
/// Since Windows 10, apps can't make themselves the default; the user confirms in Settings, which
/// <see cref="OpenWindowsDefaultAppsSettings"/> opens directly on Ember's page.
/// </summary>
public static class DefaultBrowser
{
    private const string AppName = "Ember";
    private const string ProgId = "EmberHTML";
    private const string ClientKey = @"Software\Clients\StartMenuInternet\" + AppName;
    private const string CapabilitiesKey = ClientKey + @"\Capabilities";

    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("Unknown exe path");
    private static string OpenCommand => $"\"{ExePath}\" \"%1\"";

    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications");
            return key?.GetValue(AppName) is string;
        }
    }

    /// <summary>True when the user picked Ember for https links in Windows Settings.</summary>
    public static bool IsDefault
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            return key?.GetValue("ProgId") as string == ProgId;
        }
    }

    public static void Register()
    {
        var icon = $"\"{ExePath}\",0";
        using (var progId = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue("", "Ember HTML Document");
            progId.SetValue("URL Protocol", ""); // lets the same ProgId serve http/https URLs
            using (var app = progId.CreateSubKey("Application"))
            {
                app.SetValue("ApplicationName", AppName);
                app.SetValue("ApplicationIcon", icon);
            }
            using (var defaultIcon = progId.CreateSubKey("DefaultIcon")) defaultIcon.SetValue("", icon);
            using (var command = progId.CreateSubKey(@"shell\open\command")) command.SetValue("", OpenCommand);
        }

        using (var client = Registry.CurrentUser.CreateSubKey(ClientKey))
        {
            client.SetValue("", AppName);
            using (var defaultIcon = client.CreateSubKey("DefaultIcon")) defaultIcon.SetValue("", icon);
            using (var command = client.CreateSubKey(@"shell\open\command")) command.SetValue("", $"\"{ExePath}\"");
        }

        using (var caps = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            caps.SetValue("ApplicationName", AppName);
            caps.SetValue("ApplicationDescription", "Ember, a fast gamer-styled browser");
            caps.SetValue("ApplicationIcon", icon);
            using (var files = caps.CreateSubKey("FileAssociations"))
                foreach (var ext in new[] { ".htm", ".html", ".shtml", ".xhtml", ".svg", ".webp" })
                    files.SetValue(ext, ProgId);
            using (var urls = caps.CreateSubKey("URLAssociations"))
                foreach (var scheme in new[] { "http", "https" })
                    urls.SetValue(scheme, ProgId);
            using (var menu = caps.CreateSubKey("StartMenu")) menu.SetValue("StartMenuInternet", AppName);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(AppName, CapabilitiesKey);

        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Removes everything <see cref="Register"/> wrote.</summary>
    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(ClientKey, throwOnMissingSubKey: false);
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(AppName, throwOnMissingValue: false);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>If Ember was registered from a different folder (it moved or was updated), point Windows at this copy.</summary>
    public static void RefreshRegistrationIfMoved()
    {
        if (!IsRegistered) return;
        using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
        if (command?.GetValue("") as string != OpenCommand) Register();
    }

    /// <summary>Opens Windows Settings > Default apps on Ember's page (Windows 11), or the general page.</summary>
    public static void OpenWindowsDefaultAppsSettings() =>
        Process.Start(new ProcessStartInfo($"ms-settings:defaultapps?registeredAppUser={AppName}") { UseShellExecute = true });

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
