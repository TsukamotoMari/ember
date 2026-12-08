using System.IO;
using System.Text.Json;
using Ember.Core;

namespace Ember.Services.Import;

/// <summary>Imports bookmarks and history from other browsers installed on this PC.</summary>
public static class BrowserImporter
{
    /// <summary>History rows read per source. Matches HistoryService's own cap.</summary>
    private const int HistoryLimit = 10_000;

    /// <summary>More tabs than this won't fit the tab strip usefully; the rest go to a bookmark folder.</summary>
    private const int MaxOpenedTabs = 50;

    private static readonly (string Browser, string Folder, Environment.SpecialFolder Base)[] ChromiumBrowsers =
    [
        ("Opera GX", @"Opera Software\Opera GX Stable", Environment.SpecialFolder.ApplicationData),
        ("Opera", @"Opera Software\Opera Stable", Environment.SpecialFolder.ApplicationData),
        ("Microsoft Edge", @"Microsoft\Edge\User Data", Environment.SpecialFolder.LocalApplicationData),
        ("Google Chrome", @"Google\Chrome\User Data", Environment.SpecialFolder.LocalApplicationData),
        ("Brave", @"BraveSoftware\Brave-Browser\User Data", Environment.SpecialFolder.LocalApplicationData),
        ("Vivaldi", @"Vivaldi\User Data", Environment.SpecialFolder.LocalApplicationData),
    ];

    /// <summary>Finds importable profiles. Cheap (file existence checks only); safe to call on the UI thread.</summary>
    public static IReadOnlyList<ImportSource> DetectSources()
    {
        var sources = new List<ImportSource>();
        foreach (var (browser, folder, baseFolder) in ChromiumBrowsers)
        {
            var root = Path.Combine(Environment.GetFolderPath(baseFolder), folder);
            if (Directory.Exists(root)) sources.AddRange(DetectChromiumProfiles(browser, root));
        }
        sources.AddRange(DetectFirefoxProfiles());
        return sources;
    }

    private static IEnumerable<ImportSource> DetectChromiumProfiles(string browser, string root)
    {
        static bool HasData(string dir) =>
            File.Exists(Path.Combine(dir, "Bookmarks")) || File.Exists(Path.Combine(dir, "History"));

        var names = ReadChromiumProfileNames(root);
        // Older Opera versions keep the profile directly in the root folder.
        if (HasData(root)) yield return new ImportSource(browser, "Default", root, ImportFormat.Chromium);

        var dirs = Directory.EnumerateDirectories(root)
            .Select(Path.GetFileName)
            .Where(d => d == "Default" || d!.StartsWith("Profile ", StringComparison.Ordinal))
            .OrderBy(d => d == "Default" ? "" : d, StringComparer.Ordinal);
        foreach (var dir in dirs)
        {
            var path = Path.Combine(root, dir!);
            if (HasData(path)) yield return new ImportSource(browser, names.GetValueOrDefault(dir!, dir!), path, ImportFormat.Chromium);
        }
    }

    /// <summary>Profile folder -> display name, from "Local State" (profile.info_cache.*.name).</summary>
    private static Dictionary<string, string> ReadChromiumProfileNames(string root)
    {
        var names = new Dictionary<string, string>();
        try
        {
            using var stream = new FileStream(Path.Combine(root, "Local State"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("profile", out var profile)
                && profile.TryGetProperty("info_cache", out var cache) && cache.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in cache.EnumerateObject())
                    if (entry.Value.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                        names[entry.Name] = n;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Names are cosmetic; fall back to folder names.
        }
        return names;
    }

    private static IEnumerable<ImportSource> DetectFirefoxProfiles()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox");
        var ini = Path.Combine(root, "profiles.ini");
        if (!File.Exists(ini)) yield break;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(ini);
        }
        catch (IOException)
        {
            yield break;
        }

        // profiles.ini: [ProfileN] sections with Name=, Path=, IsRelative=.
        string? name = null, path = null;
        var relative = true;
        var found = new List<ImportSource>();
        void Flush()
        {
            if (path != null)
            {
                var full = relative ? Path.Combine(root, path.Replace('/', '\\')) : path;
                if (File.Exists(Path.Combine(full, "places.sqlite")))
                    found.Add(new ImportSource("Firefox", name ?? Path.GetFileName(full), full, ImportFormat.Firefox));
            }
            name = path = null;
            relative = true;
        }
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) Flush();
            else if (line.StartsWith("Name=")) name = line[5..];
            else if (line.StartsWith("Path=")) path = line[5..];
            else if (line.StartsWith("IsRelative=")) relative = line[11..] == "1";
        }
        Flush();
        foreach (var source in found.DistinctBy(s => s.ProfilePath, StringComparer.OrdinalIgnoreCase)) yield return source;
    }

    /// <summary>
    /// Imports from <paramref name="source"/> into Ember. Call on the UI thread: file reading runs in the
    /// background, merging into history/bookmarks happens back on the UI thread. Works while the other
    /// browser is open (its locked databases are copied first). Never throws for missing/locked/corrupt
    /// files; those become <see cref="ImportResult.Warnings"/>. Throws OperationCanceledException on cancel.
    /// </summary>
    public static async Task<ImportResult> ImportAsync(IBrowserHost host, ImportSource source, ImportOptions options,
        ImportProgress? progress = null, CancellationToken cancel = default)
    {
        var warnings = new List<string>();
        List<Bookmark>? bookmarks = null;
        List<HistoryEntry>? history = null;

        if (options.Bookmarks)
        {
            progress?.Invoke($"Reading {source.Browser} bookmarks...");
            bookmarks = await Task.Run(() => ReadBookmarks(source, warnings, cancel), cancel);
        }
        if (options.History)
        {
            progress?.Invoke($"Reading {source.Browser} history...");
            history = await Task.Run(() => ReadHistory(source, warnings, cancel), cancel);
        }
        List<SessionTab>? tabs = null;
        if (options.Tabs)
        {
            progress?.Invoke($"Reading {source.Browser} open tabs...");
            tabs = await Task.Run(() => SessionReaders.Read(source, warnings, cancel), cancel);
        }
        cancel.ThrowIfCancellationRequested();

        // Merge on the UI thread: the services raise change events that panels bind to.
        progress?.Invoke("Saving...");
        var (bookmarksAdded, bookmarksPresent) = bookmarks != null ? host.Bookmarks.Import(bookmarks) : (0, 0);
        var (historyAdded, historyMerged) = history != null ? host.History.Import(history) : (0, 0);
        var (tabsOpened, tabsBookmarked) = tabs != null ? ApplyTabs(host, source, tabs, options.TabMode, warnings) : (0, 0);
        return new ImportResult(bookmarksAdded, bookmarksPresent, historyAdded, historyMerged, warnings, tabsOpened, tabsBookmarked);
    }

    private static (int Opened, int Bookmarked) ApplyTabs(IBrowserHost host, ImportSource source, List<SessionTab> tabs,
        TabImportMode mode, List<string> warnings)
    {
        // Web pages only (skips chrome://, opera://, about: pages), once each, and not ones already open here.
        var alreadyOpen = host.Tabs.Tabs.Select(t => t.PendingUrl ?? t.Url).ToHashSet();
        var web = tabs
            .Where(t => Uri.TryCreate(t.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            .DistinctBy(t => t.Url)
            .Where(t => !alreadyOpen.Contains(t.Url))
            .ToList();
        if (web.Count == 0)
        {
            warnings.Add($"{source.Browser} had no web pages open to import.");
            return (0, 0);
        }

        var toOpen = mode == TabImportMode.OpenAsTabs ? web.Take(MaxOpenedTabs).ToList() : [];
        var toBookmark = web.Skip(toOpen.Count).ToList();

        // Unloaded tabs cost no memory until clicked.
        foreach (var tab in toOpen) host.Tabs.AddUnloaded(tab.Url, tab.Title);

        var bookmarked = 0;
        if (toBookmark.Count > 0)
        {
            var folder = $"{source.Browser} / Open tabs ({DateTime.Now:MMM d})";
            (bookmarked, _) = host.Bookmarks.Import(toBookmark.Select(t => new Bookmark
            {
                Url = t.Url,
                Title = t.Title,
                Folder = folder,
                AddedUtc = DateTime.UtcNow,
            }));
            if (toOpen.Count > 0)
                warnings.Add($"Opened the first {toOpen.Count} tabs; the other {toBookmark.Count} were saved to the bookmark folder \"{folder}\".");
        }
        return (toOpen.Count, bookmarked);
    }

    // ----- Bookmarks ------------------------------------------------------------------------

    private static List<Bookmark> ReadBookmarks(ImportSource source, List<string> warnings, CancellationToken cancel) =>
        source.Format == ImportFormat.Chromium
            ? ReadChromiumBookmarks(source, warnings)
            : WithDatabase(source, "places.sqlite", "bookmarks", warnings, db => ReadFirefoxBookmarks(source, db, cancel)) ?? [];

    private static List<Bookmark> ReadChromiumBookmarks(ImportSource source, List<string> warnings)
    {
        var file = Path.Combine(source.ProfilePath, "Bookmarks");
        var result = new List<Bookmark>();
        if (!File.Exists(file))
        {
            warnings.Add($"{source.DisplayName} has no bookmarks file.");
            return result;
        }
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("roots", out var roots)) return result;

            foreach (var root in roots.EnumerateObject())
            {
                if (root.Value.ValueKind != JsonValueKind.Object) continue;
                if (root.Value.TryGetProperty("type", out _))
                {
                    Walk(root.Value, $"{source.Browser} / {ChromiumRootLabel(root.Name, root.Value)}", result);
                }
                else
                {
                    // Opera's "custom_root" groups its own trees: speed dial, unsorted, other bookmarks, trash...
                    foreach (var sub in root.Value.EnumerateObject())
                    {
                        if (sub.Name is "trash" or "pinboard" or "unsyncedPinboard" || sub.Value.ValueKind != JsonValueKind.Object) continue;
                        Walk(sub.Value, $"{source.Browser} / {ChromiumRootLabel(sub.Name, sub.Value)}", result);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            var reason = ex switch
            {
                JsonException => "the file is damaged",
                UnauthorizedAccessException => "access denied",
                _ => "the file is locked",
            };
            warnings.Add($"Couldn't read {source.Browser} bookmarks ({reason}).");
        }
        return result;
    }

    private static string ChromiumRootLabel(string key, JsonElement node) => key switch
    {
        "bookmark_bar" => "Bookmarks bar",
        "other" => "Other bookmarks",
        "synced" => "Mobile bookmarks",
        _ => node.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name ? name : key,
    };

    private static void Walk(JsonElement node, string folder, List<Bookmark> result)
    {
        if (!node.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array) return;
        foreach (var child in children.EnumerateArray())
        {
            var type = child.TryGetProperty("type", out var t) ? t.GetString() : null;
            var name = child.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (type == "url" && child.TryGetProperty("url", out var u) && u.GetString() is { } url)
            {
                result.Add(new Bookmark
                {
                    Url = url,
                    Title = name,
                    Folder = folder,
                    AddedUtc = ChromiumTime(child.TryGetProperty("date_added", out var d) ? d.GetString() : null),
                });
            }
            else if (type == "folder")
            {
                Walk(child, $"{folder} / {name}", result);
            }
        }
    }

    private static List<Bookmark> ReadFirefoxBookmarks(ImportSource source, SqliteDb db, CancellationToken cancel)
    {
        var rows = db.Query(
            "SELECT b.id, b.parent, b.type, b.title, b.guid, p.url, b.dateAdded " +
            "FROM moz_bookmarks b LEFT JOIN moz_places p ON p.id = b.fk",
            r => (Id: r.Int64(0), Parent: r.Int64(1), Type: r.Int64(2), Title: r.Text(3) ?? "",
                  Guid: r.Text(4) ?? "", Url: r.Text(5), Added: r.Int64(6)),
            cancel);
        var byId = rows.ToDictionary(r => r.Id);

        string? FolderPath(long parentId)
        {
            var parts = new List<string>();
            for (var id = parentId; byId.TryGetValue(id, out var folder); id = folder.Parent)
            {
                switch (folder.Guid)
                {
                    case "root________": return string.Join(" / ", Enumerable.Reverse(parts));
                    case "tags________": return null; // tag folders duplicate real bookmarks
                    case "menu________": parts.Add("Bookmarks menu"); break;
                    case "toolbar_____": parts.Add("Bookmarks toolbar"); break;
                    case "unfiled_____": parts.Add("Other bookmarks"); break;
                    case "mobile______": parts.Add("Mobile bookmarks"); break;
                    default: parts.Add(folder.Title); break;
                }
                if (folder.Parent == id) break; // defensive: self-parented row
            }
            return string.Join(" / ", Enumerable.Reverse(parts));
        }

        var result = new List<Bookmark>();
        foreach (var row in rows)
        {
            if (row.Type != 1 || row.Url == null) continue; // 1 = bookmark (2 = folder, 3 = separator)
            var folder = FolderPath(row.Parent);
            if (folder == null) continue;
            result.Add(new Bookmark
            {
                Url = row.Url,
                Title = row.Title,
                Folder = folder.Length == 0 ? source.Browser : $"{source.Browser} / {folder}",
                AddedUtc = row.Added > 0 ? DateTime.UnixEpoch.AddTicks(row.Added * 10) : DateTime.UtcNow,
            });
        }
        return result;
    }

    // ----- History --------------------------------------------------------------------------

    private static List<HistoryEntry> ReadHistory(ImportSource source, List<string> warnings, CancellationToken cancel)
    {
        var (file, sql, toUtc) = source.Format == ImportFormat.Chromium
            ? ("History",
               $"SELECT url, title, visit_count, last_visit_time FROM urls WHERE hidden = 0 AND last_visit_time > 0 " +
               $"ORDER BY last_visit_time DESC LIMIT {HistoryLimit}",
               (Func<long, DateTime>)(t => ChromiumTime(t)))
            : ("places.sqlite",
               $"SELECT url, title, visit_count, last_visit_date FROM moz_places WHERE hidden = 0 AND last_visit_date > 0 " +
               $"ORDER BY last_visit_date DESC LIMIT {HistoryLimit}",
               t => DateTime.UnixEpoch.AddTicks(t * 10));

        return WithDatabase(source, file, "history", warnings, db => db.Query(sql, r => new HistoryEntry
        {
            Url = r.Text(0) ?? "",
            Title = r.Text(1) ?? "",
            VisitCount = (int)Math.Clamp(r.Int64(2), 1, int.MaxValue),
            LastVisitUtc = toUtc(r.Int64(3)),
        }, cancel)) ?? [];
    }

    /// <summary>Copies the (possibly locked) database, runs <paramref name="read"/>, and turns failures into warnings.</summary>
    private static T? WithDatabase<T>(ImportSource source, string fileName, string what, List<string> warnings, Func<SqliteDb, T> read)
        where T : class
    {
        var file = Path.Combine(source.ProfilePath, fileName);
        if (!File.Exists(file))
        {
            warnings.Add($"{source.DisplayName} has no {what} to import.");
            return null;
        }
        using var copy = TempDatabaseCopy.TryCreate(file, out var error);
        if (copy == null)
        {
            warnings.Add($"Couldn't read {source.Browser} {what} ({error}). Close {source.Browser} and try again.");
            return null;
        }
        try
        {
            using var db = SqliteDb.Open(copy.Path);
            return read(db);
        }
        catch (SqliteException ex)
        {
            warnings.Add($"Couldn't read {source.Browser} {what}: {ex.Message}");
            return null;
        }
        catch (DllNotFoundException)
        {
            warnings.Add($"Couldn't read {source.Browser} {what}: Windows' SQLite library (winsqlite3.dll) is missing.");
            return null;
        }
    }

    /// <summary>Chromium timestamps are microseconds since 1601-01-01 UTC (FILETIME / 10).</summary>
    private static DateTime ChromiumTime(long microseconds)
    {
        try
        {
            return microseconds > 0 ? DateTime.FromFileTimeUtc(microseconds * 10) : DateTime.UtcNow;
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.UtcNow;
        }
    }

    private static DateTime ChromiumTime(string? microseconds) =>
        long.TryParse(microseconds, out var us) ? ChromiumTime(us) : DateTime.UtcNow;
}
