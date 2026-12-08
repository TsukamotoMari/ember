using System.IO;
using Ember.Core;

namespace Ember.Features.Cleaner;

/// <summary>How much disk the browser profile's clearable parts take.</summary>
internal static class ProfileUsage
{
    private static readonly string[] CacheFolders = ["Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage"];
    private static readonly string[] SiteDataFolders =
        ["IndexedDB", "Local Storage", "Session Storage", "File System", "Network", "WebStorage"];

    private static string DefaultProfile => Path.Combine(Paths.Profile, "EBWebView", "Default");

    /// <summary>Walks the folders; run it off the UI thread.</summary>
    public static (long Cache, long SiteData) Measure() =>
        (Size(CacheFolders.Select(f => Path.Combine(DefaultProfile, f))),
         Size(SiteDataFolders.Select(f => Path.Combine(DefaultProfile, f))));

    internal static long Size(IEnumerable<string> folders)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long total = 0;
        foreach (var folder in folders)
        {
            try
            {
                var directory = new DirectoryInfo(folder);
                if (!directory.Exists) continue;
                foreach (var file in directory.EnumerateFiles("*", options))
                {
                    try
                    {
                        total += file.Length;
                    }
                    catch (IOException)
                    {
                        // The browser deleted it while we were looking.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return total;
    }
}
