using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Ember.Core;

namespace Ember.Services;

/// <summary>A newer release whose installer has been downloaded and verified.</summary>
public sealed record ReadyUpdate(Version Version, string SetupPath);

/// <summary>What the latest GitHub release offers, parsed from the releases API.</summary>
public sealed record ReleaseInfo(Version Version, string DownloadUrl, string Sha256, long Size);

/// <summary>
/// Auto-update from GitHub Releases. Only an installed copy updates itself (never a dev build). The
/// installer is downloaded only from this repository's release URL, must match the SHA-256 digest GitHub
/// publishes for the asset, and is run as "--silent --wait-pid --relaunch" after Ember exits.
/// </summary>
public static class Updater
{
    public const string SetupAssetName = "Ember-Setup.exe";
    private const long MaxSetupBytes = 100L * 1024 * 1024;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    public static Version CurrentVersion =>
        typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    /// <summary>Only the copy installed by Ember-Setup updates itself.</summary>
    public static bool IsInstalledCopy =>
        Path.GetDirectoryName(Environment.ProcessPath) is { } dir
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstallInfo.InstallDir)), StringComparison.OrdinalIgnoreCase);

    public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc) => lastCheckUtc is not { } last || nowUtc - last >= CheckInterval;

    /// <summary>Parses the releases/latest JSON. Null when there's no usable installer asset or version.</summary>
    internal static ReleaseInfo? ParseRelease(string json, string repo)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        if (!root.TryGetProperty("tag_name", out var tag) || ParseVersion(tag.GetString()) is not { } version) return null;
        if (!root.TryGetProperty("assets", out var assets)) return null;

        var expectedPrefix = $"https://github.com/{repo}/releases/download/";
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != SetupAssetName) continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (!url.StartsWith(expectedPrefix, StringComparison.Ordinal)) return null; // only this repo's releases
            if (digest is not { } dg || !dg.StartsWith("sha256:", StringComparison.Ordinal)) return null; // never run unverified
            var sha = dg["sha256:".Length..].ToLowerInvariant();
            if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null;
            if (size is <= 0 or > MaxSetupBytes) return null;
            return new ReleaseInfo(version, url, sha, size);
        }
        return null;
    }

    /// <summary>"v1.2.3" or "1.2" -> Version(1,2,3)/(1,2,0); anything else -> null.</summary>
    internal static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim().TrimStart('v', 'V');
        var dash = text.IndexOfAny(['-', '+']);
        if (dash >= 0) text = text[..dash];
        if (!Version.TryParse(text, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Checks GitHub and, if there's a newer release, downloads and verifies its installer.</summary>
    public static async Task<ReadyUpdate?> CheckAndDownloadAsync(HttpClient http, CancellationToken cancel)
    {
        var repo = InstallInfo.GitHubRepo;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        request.Headers.UserAgent.ParseAdd("Ember-Updater");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) return null; // 404 = no releases yet
        var release = ParseRelease(await response.Content.ReadAsStringAsync(cancel), repo);
        if (release == null || release.Version <= CurrentVersion) return null;

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Ember-update")).FullName;
        var path = Path.Combine(folder, $"Ember-Setup-{release.Version}.exe");
        if (File.Exists(path) && await HashAsync(path, cancel) == release.Sha256) return new ReadyUpdate(release.Version, path);

        var partial = path + ".part";
        using (var download = await http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            download.EnsureSuccessStatusCode();
            await using var source = await download.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(partial);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                total += read;
                if (total > MaxSetupBytes) throw new InvalidDataException("Update is larger than expected");
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
        }
        if (await HashAsync(partial, cancel) != release.Sha256)
        {
            File.Delete(partial);
            Log.Warn($"Update {release.Version}: checksum mismatch, discarded");
            return null;
        }
        File.Move(partial, path, overwrite: true);
        return new ReadyUpdate(release.Version, path);
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static Task<string>? _running;

    /// <summary>A verified update waiting for a restart; windows show an Update button while it's set.</summary>
    public static ReadyUpdate? Ready { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="Ready"/> becomes available.</summary>
    public static event Action? ReadyChanged;

    /// <summary>
    /// Runs a check (once at a time). Automatic checks respect the setting and the daily interval; a manual
    /// check always runs. Returns a short message for the user. Call on the UI thread.
    /// </summary>
    public static Task<string> RunCheckAsync(EmberSettings settings, bool manual) => _running ??= RunCoreAsync(settings, manual);

    private static async Task<string> RunCoreAsync(EmberSettings settings, bool manual)
    {
        try
        {
            if (Ready != null) return $"Ember {Ready.Version} is ready. Restart Ember to update.";
            if (!IsInstalledCopy) return "This copy of Ember wasn't installed with Ember-Setup, so it doesn't update itself.";
            if (!manual && (!settings.AutoUpdate || !IsDue(settings.LastUpdateCheckUtc, DateTime.UtcNow))) return "";

            settings.LastUpdateCheckUtc = DateTime.UtcNow;
            settings.Save();
            var update = await CheckAndDownloadAsync(Http, CancellationToken.None);
            if (update == null) return $"Ember is up to date ({CurrentVersion}).";
            Ready = update;
            Log.Info($"Update {update.Version} downloaded and verified");
            ReadyChanged?.Invoke();
            return $"Ember {update.Version} is ready. Restart Ember to update.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Log.Warn("Update check failed", ex);
            return "Couldn't check for updates. Check your connection and try again.";
        }
        finally
        {
            _running = null;
        }
    }

    /// <summary>Starts the installer, which waits for this process to exit, installs and reopens Ember.</summary>
    public static void Apply(ReadyUpdate update)
    {
        Process.Start(new ProcessStartInfo(update.SetupPath,
            $"--silent --relaunch --wait-pid {Environment.ProcessId}") { UseShellExecute = false });
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).ToLowerInvariant();
    }
}
