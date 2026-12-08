using System.IO;

namespace Ember.Core;

/// <summary>Well-known locations. User data lives in %LOCALAPPDATA%\Ember; app assets ship next to the exe.</summary>
public static class Paths
{
    public static string Root { get; } = Dir(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ember"));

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
