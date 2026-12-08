using System.IO;

namespace Ember.Core;

/// <summary>Well-known locations. User data lives in %LOCALAPPDATA%\Ember; app assets ship next to the exe.</summary>
public static class Paths
{
    /// <summary>
    /// %LOCALAPPDATA%\Ember, or the folder in the EMBER_HOME environment variable (tests, side-by-side
    /// dev copies, portable installs) so a test run never touches the user's real data.
    /// </summary>
    public static string Root { get; } = Dir(
        Environment.GetEnvironmentVariable("EMBER_HOME") is { Length: > 0 } home
            ? Path.GetFullPath(home)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ember"));

    public static string Logs => Dir(Path.Combine(Root, "Logs"));

    /// <summary>WebView2 user data folder (cookies, cache, extensions).</summary>
    public static string Profile => Dir(Path.Combine(Root, "Profile"));

    /// <summary>Ember's own JSON state (settings, history, bookmarks, block lists).</summary>
    public static string Data => Dir(Path.Combine(Root, "Data"));

    public static string Assets => Path.Combine(AppContext.BaseDirectory, "Assets");
    public static string NewTabAssets => Path.Combine(Assets, "NewTab");

    private static string Dir(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
