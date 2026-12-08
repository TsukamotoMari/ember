using System.IO;
using Ember.Core;

namespace Ember.Features.Theming;

/// <summary>
/// Copies a user-picked image into %LOCALAPPDATA%\Ember\Wallpapers. The new tab page loads it from the
/// virtual host below; the random file name keeps other websites from guessing the URL.
/// </summary>
public static class WallpaperStore
{
    public const string VirtualHost = "ember.wallpaper";
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"];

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

    public static string FileFilter => "Images|" + string.Join(";", Extensions.Select(e => "*" + e));

    public static string? UrlFor(EmberSettings settings) =>
        settings.WallpaperFile.Length > 0 && File.Exists(Path.Combine(Folder, settings.WallpaperFile))
            ? $"https://{VirtualHost}/{Uri.EscapeDataString(settings.WallpaperFile)}"
            : null;

    public static async Task SetAsync(EmberSettings settings, string sourcePath)
    {
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!Extensions.Contains(ext)) throw new InvalidOperationException("That file type is not a supported image.");

        var name = Guid.NewGuid().ToString("N") + ext;
        await Task.Run(() => File.Copy(sourcePath, Path.Combine(Folder, name)));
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
        await Task.Run(() =>
        {
            try
            {
                File.Delete(Path.Combine(Folder, old));
            }
            catch (IOException)
            {
                // Still open by a renderer; it is only an orphaned copy.
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }
}
