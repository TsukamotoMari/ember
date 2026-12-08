using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Ember.Core;
using Microsoft.Win32;

namespace Ember.Setup;

/// <summary>Thrown for problems the user can fix (Ember still running, payload missing); the message is shown as-is.</summary>
public sealed class InstallException(string message) : Exception(message);

public static class Installer
{
    public static Stream? OpenPayload() => typeof(Installer).Assembly.GetManifestResourceStream("payload.zip");

    public static bool IsEmberRunningFrom(string dir)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallInfo.ExeName)))
        {
            using (process)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path != null && path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Exited meanwhile, or not ours to inspect: not running from our folder.
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Installs (or updates) Ember into <paramref name="dir"/>: extract to a staging folder, swap it in,
    /// then register the uninstall entry and shortcuts. The old copy stays in place if extraction fails.
    /// </summary>
    public static string Install(Stream payload, string dir, bool desktopShortcut, Action<string> status)
    {
        if (IsEmberRunningFrom(dir)) throw new InstallException("Ember is running. Close all Ember windows and try again.");

        var staging = dir + ".new";
        var old = dir + ".old";
        DeleteOurFolder(dir, staging);
        DeleteOurFolder(dir, old);

        status("Copying files...");
        ZipFile.ExtractToDirectory(payload, staging);
        var stagedExe = Path.Combine(staging, InstallInfo.ExeName);
        if (!File.Exists(stagedExe))
        {
            DeleteOurFolder(dir, staging);
            throw new InstallException("The installer is damaged (Ember.exe is missing). Download it again.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
        if (Directory.Exists(dir)) Directory.Move(dir, old);
        try
        {
            Directory.Move(staging, dir);
        }
        catch
        {
            if (Directory.Exists(old) && !Directory.Exists(dir)) Directory.Move(old, dir); // put the previous version back
            throw;
        }
        DeleteOurFolder(dir, old);

        status("Registering...");
        var exe = Path.Combine(dir, InstallInfo.ExeName);
        var version = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0] ?? "0.0.0";
        var size = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        using (var key = Registry.CurrentUser.CreateSubKey(InstallInfo.UninstallKey))
        {
            foreach (var (name, value) in InstallInfo.UninstallValues(dir, version, size))
                key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
        }

        status("Creating shortcuts...");
        CreateShortcut(InstallInfo.StartMenuShortcut, exe, dir);
        if (desktopShortcut) CreateShortcut(InstallInfo.DesktopShortcut, exe, dir);
        return exe;
    }

    /// <summary>Removes a staging/backup folder, but only a sibling of the install dir named "&lt;dir&gt;.new/.old".</summary>
    private static void DeleteOurFolder(string dir, string path)
    {
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(dir), StringComparison.OrdinalIgnoreCase)) return;
        if (path != dir + ".new" && path != dir + ".old") return;
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static void CreateShortcut(string path, string target, string workingDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InstallException("Windows Script Host is unavailable, so shortcuts can't be created.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = target;
            link.WorkingDirectory = workingDir;
            link.IconLocation = target + ",0";
            link.Description = "Ember browser";
            link.Save();
            Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
