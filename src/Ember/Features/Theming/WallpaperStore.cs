using System.IO;
using Ember.Core;

namespace Ember.Features.Theming;

/// <summary>
/// Copies a user-picked image or video into %LOCALAPPDATA%\Ember\Wallpapers. The new tab page loads it from the
/// virtual host below; the random file name keeps other websites from guessing the URL.
/// </summary>
public static class WallpaperStore
{
    public const string VirtualHost = "ember.wallpaper";
    internal const long MaxVideoBytes = 200L * 1024 * 1024;
    private static readonly string[] Images = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"];
    private static readonly string[] Videos = [".mp4", ".webm"];

    public static event EventHandler? Changed;

    public static string Folder
    {
        get
        {
            var path = Path.Combine(Paths.Root, "Wallpapers");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public static string FileFilter =>
        $"Images and videos|{Pattern(Images.Concat(Videos))}|Images|{Pattern(Images)}|Videos|{Pattern(Videos)}";

    private static string Pattern(IEnumerable<string> extensions) => string.Join(";", extensions.Select(e => "*" + e));

    public static bool IsVideo(string fileName) =>
        Videos.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

    /// <summary>Why a picked file can't be a wallpaper, or null when it can.</summary>
    internal static string? Rejection(string fileName, long length)
    {
        if (IsVideo(fileName))
            return length > MaxVideoBytes
                ? $"That video is {SizeText.Format(length)}. The limit is {SizeText.Format(MaxVideoBytes)}."
                : null;
        return Images.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)
            ? null
            : "Pick an image, or an MP4 or WebM video.";
    }

    public static string? UrlFor(EmberSettings settings) =>
        settings.WallpaperFile.Length > 0 && File.Exists(Path.Combine(Folder, settings.WallpaperFile))
            ? $"https://{VirtualHost}/{Uri.EscapeDataString(settings.WallpaperFile)}"
            : null;

    public static async Task SetAsync(EmberSettings settings, string sourcePath)
    {
        var name = Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath).ToLowerInvariant();
        await Task.Run(() =>
        {
            if (Rejection(sourcePath, new FileInfo(sourcePath).Length) is { } problem)
                throw new InvalidOperationException(problem);
            var target = Path.Combine(Folder, name);
            try
            {
                File.Copy(sourcePath, target);
            }
            catch (IOException)
            {
                TryDelete(target); // e.g. disk full: don't leave half a video behind
                throw;
            }
        });
        await ReplaceAsync(settings, name);
    }

    public static Task ClearAsync(EmberSettings settings) => ReplaceAsync(settings, "");

    private static async Task ReplaceAsync(EmberSettings settings, string name)
    {
        var old = settings.WallpaperFile;
        settings.WallpaperFile = name;
        settings.Save();
        Changed?.Invoke(null, EventArgs.Empty);
        if (old.Length == 0) return;
        // A new tab page may still be reading the old file; give it a moment to let go.
        var path = Path.Combine(Folder, old);
        for (var attempt = 0; attempt < 5 && !await Task.Run(() => TryDelete(path)); attempt++)
            await Task.Delay(TimeSpan.FromSeconds(1));
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // worst case an orphaned copy
        }
    }
}
