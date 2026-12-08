using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Ember.Core;

namespace Ember.Services;

/// <summary>
/// A release version: numbers plus an optional pre-release label ("1.0.0-alpha"). Ordered like SemVer for
/// our purposes: 1.0.0-alpha &lt; 1.0.0-alpha.2 &lt; 1.0.0-beta &lt; 1.0.0.
/// </summary>
public sealed record AppVersion(Version Number, string? Pre) : IComparable<AppVersion>
{
    public bool IsPrerelease => Pre != null;

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        var byNumber = Number.CompareTo(other.Number);
        if (byNumber != 0) return byNumber;
        if (Pre == other.Pre) return 0;
        if (Pre == null) return 1;        // a release outranks its pre-releases
        if (other.Pre == null) return -1;
        return string.CompareOrdinal(Pre, other.Pre);
    }

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;

    public override string ToString() => Pre == null ? Number.ToString() : $"{Number}-{Pre}";
}

/// <summary>A newer release whose installer has been downloaded and verified.</summary>
public sealed record ReadyUpdate(AppVersion Version, string SetupPath);

/// <summary>What a GitHub release offers, parsed from the releases API.</summary>
public sealed record ReleaseInfo(AppVersion Version, string DownloadUrl, string Sha256, long Size);

/// <summary>
/// Auto-update from GitHub Releases. Only an installed copy updates itself (never a dev build). The
/// installer is downloaded only from this repository's release URL, must match the SHA-256 digest GitHub
/// publishes for the asset, and is run as "--silent --wait-pid --relaunch" after Ember exits.
/// Stable builds only take stable releases; pre-release builds (alpha/beta) also take newer pre-releases.
/// </summary>
public static class Updater
{
    public const string SetupAssetName = "Ember-Setup.exe";
    private const long MaxSetupBytes = 100L * 1024 * 1024;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    /// <summary>From the informational version ("1.0.0-alpha+commit"), which carries the pre-release label.</summary>
    public static AppVersion CurrentVersion =>
        ParseVersion(typeof(Updater).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion)
        ?? new AppVersion(new Version(0, 0, 0), null);

    /// <summary>Only the copy installed by Ember-Setup updates itself.</summary>
    public static bool IsInstalledCopy =>
        Path.GetDirectoryName(Environment.ProcessPath) is { } dir
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstallInfo.InstallDir)), StringComparison.OrdinalIgnoreCase);

    public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc) => lastCheckUtc is not { } last || nowUtc - last >= CheckInterval;

    /// <summary>
    /// From the releases list JSON, the highest release newer than <paramref name="current"/> that this build may take
    /// (pre-releases only if <paramref name="current"/> is one) and that has a trustworthy installer. Null if none.
    /// </summary>
    internal static ReleaseInfo? SelectUpdate(string releasesJson, string repo, AppVersion current)
    {
        using var doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        ReleaseInfo? best = null;
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (ParseRelease(release, repo, allowPrerelease: current.IsPrerelease) is not { } info) continue;
            if (info.Version > current && (best == null || info.Version > best.Version)) best = info;
        }
        return best;
    }

    /// <summary>One release object. Null when it's a draft, a disallowed pre-release, or has no usable installer.</summary>
    internal static ReleaseInfo? ParseRelease(JsonElement root, string repo, bool allowPrerelease)
    {
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean() && !allowPrerelease) return null;
        if (!root.TryGetProperty("tag_name", out var tag) || ParseVersion(tag.GetString()) is not { } version) return null;
        if (version.IsPrerelease && !allowPrerelease) return null;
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

    /// <summary>"v1.2.3", "1.2", "1.0.0-alpha.2+abc" -> AppVersion; anything else -> null.</summary>
    internal static AppVersion? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim().TrimStart('v', 'V');
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        string? label = null;
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            label = text[(dash + 1)..].ToLowerInvariant();
            text = text[..dash];
            if (label.Length == 0 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')) return null;
        }
        if (!Version.TryParse(text, out var v)) return null;
        return new AppVersion(new Version(v.Major, v.Minor, Math.Max(0, v.Build)), label);
    }

    /// <summary>Checks GitHub and, if there's a newer release, downloads and verifies its installer.</summary>
    public static async Task<ReadyUpdate?> CheckAndDownloadAsync(HttpClient http, CancellationToken cancel)
    {
        var repo = InstallInfo.GitHubRepo;
        // The list (not /latest, which skips pre-releases) so alpha/beta builds can follow their channel.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases?per_page=20");
        request.Headers.UserAgent.ParseAdd("Ember-Updater");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) return null;
        var release = SelectUpdate(await response.Content.ReadAsStringAsync(cancel), repo, CurrentVersion);
        if (release == null) return null;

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
