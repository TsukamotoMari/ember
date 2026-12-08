using System.IO;

namespace Ember.Core;

/// <summary>
/// Where a per-user install lives and what it registers. Shared (as a linked source file) by Ember.exe,
/// which uninstalls itself, and Ember.Setup, which installs; keep it free of dependencies on either.
/// </summary>
public static class InstallInfo
{
    public const string AppName = "Ember";
    public const string ExeName = "Ember.exe";
    public const string Publisher = "Ember";
    public const string UninstallFlag = "--uninstall";
    /// <summary>"owner/name" of the GitHub repository whose Releases carry Ember-Setup.exe (auto-update).</summary>
    public const string GitHubRepo = "TsukamotoMari/ember";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName;

    /// <summary>%LOCALAPPDATA%\Programs\Ember (per user, no admin), or EMBER_INSTALL_DIR for tests.</summary>
    public static string InstallDir =>
        Environment.GetEnvironmentVariable("EMBER_INSTALL_DIR") is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");

    public static string DesktopShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    /// <summary>Values for the "Apps &amp; features" entry (strings and DWORDs).</summary>
    public static IReadOnlyList<(string Name, object Value)> UninstallValues(string installDir, string version, long sizeBytes)
    {
        var exe = Path.Combine(installDir, ExeName);
        return
        [
            ("DisplayName", AppName),
            ("DisplayVersion", version),
            ("Publisher", Publisher),
            ("DisplayIcon", $"\"{exe}\",0"),
            ("InstallLocation", installDir),
            ("UninstallString", $"\"{exe}\" {UninstallFlag}"),
            ("NoModify", 1),
            ("NoRepair", 1),
            ("EstimatedSize", (int)Math.Clamp(sizeBytes / 1024, 0, int.MaxValue)),
        ];
    }

    /// <summary>
    /// True only for a folder it is safe to delete wholesale on uninstall: our install folder, not a drive
    /// root or a short path, and containing Ember.exe.
    /// </summary>
    public static bool IsSafeToDelete(string directory)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstallDir));
        return string.Equals(full, expected, StringComparison.OrdinalIgnoreCase)
            && Path.GetPathRoot(full)?.TrimEnd('\\') != full.TrimEnd('\\')
            && full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length >= 3
            && File.Exists(Path.Combine(full, ExeName));
    }
}
