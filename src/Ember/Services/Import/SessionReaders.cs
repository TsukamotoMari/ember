using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Ember.Services.Import;

/// <summary>A tab that was open in another browser.</summary>
internal sealed record SessionTab(string Url, string Title);

/// <summary>
/// Reads the open tabs of another browser's most recent session.
/// Chromium: "Sessions/Session_*" SNSS command logs (undocumented, append-only; replayed here).
/// Firefox: sessionstore JSON compressed with Mozilla's LZ4 container ("mozLz40\0").
/// </summary>
internal static class SessionReaders
{
    /// <summary>Returns tabs in window/tab order, or null with a user-facing warning added.</summary>
    public static List<SessionTab>? Read(ImportSource source, List<string> warnings, CancellationToken cancel) =>
        source.Format == ImportFormat.Chromium ? ReadChromium(source, warnings, cancel) : ReadFirefox(source, warnings);

    // ----- Chromium (SNSS) ------------------------------------------------------------------

    // Command ids from Chromium's session_service_commands.cc. Unknown ids (Opera/Edge extras) are skipped.
    private const byte SetTabWindow = 0;
    private const byte SetTabIndexInWindow = 2;
    private const byte UpdateTabNavigation = 6;
    private const byte SetSelectedNavigationIndex = 7;
    private const byte SetWindowType = 9;
    private const byte TabClosed = 16;
    private const byte WindowClosed = 17;

    private sealed class TabState
    {
        public int Window = -1;
        public int Index;
        public int SelectedNav = -1;
        public bool Closed;
        public readonly SortedDictionary<int, SessionTab> Navigations = new();
    }

    private static List<SessionTab>? ReadChromium(ImportSource source, List<string> warnings, CancellationToken cancel)
    {
        var dir = Path.Combine(source.ProfilePath, "Sessions");
        var candidates = Directory.Exists(dir)
            ? new DirectoryInfo(dir).GetFiles("Session_*").OrderByDescending(f => f.LastWriteTimeUtc).ToList()
            : [];
        // Pre-2021 Chromium kept "Current Session" in the profile root.
        var legacy = new FileInfo(Path.Combine(source.ProfilePath, "Current Session"));
        if (legacy.Exists) candidates.Add(legacy);
        if (candidates.Count == 0)
        {
            warnings.Add($"{source.DisplayName} has no saved session to import tabs from.");
            return null;
        }

        // The running browser locks its live session file outright, so fall back to the newest readable one.
        for (var i = 0; i < candidates.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] data;
            try
            {
                using var stream = new FileStream(candidates[i].FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                data = new byte[stream.Length];
                stream.ReadExactly(data);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            var tabs = ParseSnss(data);
            if (tabs == null)
            {
                warnings.Add($"{source.Browser}'s session file is in a format Ember can't read (it may be encrypted or from a newer version).");
                return null;
            }
            if (i > 0)
                warnings.Add($"{source.Browser} is open, so these are the tabs from its previous session. Close {source.Browser} to import the tabs you have open right now.");
            return tabs;
        }
        warnings.Add($"Couldn't read {source.Browser}'s open tabs (the files are locked). Close {source.Browser} and try again.");
        return null;
    }

    /// <summary>Replays an SNSS log into the final set of open tabs. Returns null if the file isn't a readable SNSS log.</summary>
    internal static List<SessionTab>? ParseSnss(ReadOnlySpan<byte> data)
    {
        // Header: "SNSS" + int32 version. 1 and 3 are plain; 2 and 4 are encrypted.
        if (data.Length < 8 || !data[..4].SequenceEqual("SNSS"u8)) return null;
        var version = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (version is not (1 or 3)) return null;

        var tabs = new Dictionary<int, TabState>();
        var closedWindows = new HashSet<int>();
        var nonNormalWindows = new HashSet<int>();
        var windowOrder = new List<int>();
        TabState Tab(int id) => tabs.TryGetValue(id, out var t) ? t : tabs[id] = new TabState();

        var pos = 8;
        while (pos + 2 <= data.Length)
        {
            int size = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            pos += 2;
            if (size == 0 || pos + size > data.Length) break; // truncated tail from a crash: keep what we have
            var id = data[pos];
            var payload = data.Slice(pos + 1, size - 1);
            pos += size;

            switch (id)
            {
                case SetTabWindow when payload.Length >= 8:
                {
                    var window = I32(payload, 0);
                    Tab(I32(payload, 4)).Window = window;
                    if (!windowOrder.Contains(window)) windowOrder.Add(window);
                    break;
                }
                case SetTabIndexInWindow when payload.Length >= 8:
                    Tab(I32(payload, 0)).Index = I32(payload, 4);
                    break;
                case SetSelectedNavigationIndex when payload.Length >= 8:
                    Tab(I32(payload, 0)).SelectedNav = I32(payload, 4);
                    break;
                case SetWindowType when payload.Length >= 8:
                    if (I32(payload, 4) != 0) nonNormalWindows.Add(I32(payload, 0)); // 0 = normal browser window
                    else nonNormalWindows.Remove(I32(payload, 0));
                    break;
                case TabClosed when payload.Length >= 4:
                    Tab(I32(payload, 0)).Closed = true;
                    break;
                case WindowClosed when payload.Length >= 4:
                    closedWindows.Add(I32(payload, 0));
                    break;
                case UpdateTabNavigation:
                    if (TryReadNavigation(payload, out var tabId, out var navIndex, out var nav))
                        Tab(tabId).Navigations[navIndex] = nav;
                    break;
            }
        }

        var result = new List<SessionTab>();
        foreach (var window in windowOrder)
        {
            if (closedWindows.Contains(window) || nonNormalWindows.Contains(window)) continue;
            foreach (var tab in tabs.Values.Where(t => t.Window == window && !t.Closed).OrderBy(t => t.Index))
            {
                if (tab.Navigations.Count == 0) continue;
                var nav = tab.Navigations.TryGetValue(tab.SelectedNav, out var selected) ? selected : tab.Navigations.Last().Value;
                result.Add(nav);
            }
        }
        return result;
    }

    /// <summary>
    /// UpdateTabNavigation payload is a base::Pickle: uint32 payload size, int32 tab id, int32 navigation
    /// index, std::string url (int32 length + bytes, padded to 4), std::u16string title (int32 chars + UTF-16).
    /// </summary>
    private static bool TryReadNavigation(ReadOnlySpan<byte> p, out int tabId, out int index, out SessionTab nav)
    {
        tabId = index = 0;
        nav = null!;
        if (p.Length < 16) return false;
        tabId = I32(p, 4);
        index = I32(p, 8);
        var urlLength = I32(p, 12);
        var offset = 16;
        if (urlLength < 0 || offset + urlLength > p.Length) return false;
        var url = Encoding.UTF8.GetString(p.Slice(offset, urlLength));
        offset += (urlLength + 3) & ~3;

        var title = "";
        if (offset + 4 <= p.Length)
        {
            var chars = I32(p, offset);
            offset += 4;
            if (chars > 0 && offset + chars * 2 <= p.Length)
                title = Encoding.Unicode.GetString(p.Slice(offset, chars * 2));
        }
        nav = new SessionTab(url, title);
        return true;
    }

    private static int I32(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadInt32LittleEndian(s[offset..]);

    // ----- Firefox (mozLz4 sessionstore) ----------------------------------------------------

    private static List<SessionTab>? ReadFirefox(ImportSource source, List<string> warnings)
    {
        // recovery.jsonlz4 is written every few seconds while Firefox runs; sessionstore.jsonlz4 on a clean exit.
        var files = new[]
            {
                Path.Combine(source.ProfilePath, "sessionstore-backups", "recovery.jsonlz4"),
                Path.Combine(source.ProfilePath, "sessionstore.jsonlz4"),
                Path.Combine(source.ProfilePath, "sessionstore-backups", "previous.jsonlz4"),
            }
            .Select(f => new FileInfo(f))
            .Where(f => f.Exists)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        if (files.Count == 0)
        {
            warnings.Add($"{source.DisplayName} has no saved session to import tabs from.");
            return null;
        }

        foreach (var file in files)
        {
            try
            {
                byte[] raw;
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    raw = new byte[stream.Length];
                    stream.ReadExactly(raw);
                }
                using var doc = JsonDocument.Parse(MozLz4Decode(raw));
                return ParseFirefoxSession(doc.RootElement);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // Try the next (older) copy.
            }
        }
        warnings.Add($"Couldn't read Firefox's open tabs (the session file is locked or damaged).");
        return null;
    }

    internal static List<SessionTab> ParseFirefoxSession(JsonElement root)
    {
        var result = new List<SessionTab>();
        if (!root.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array) return result;
        foreach (var window in windows.EnumerateArray())
        {
            if (!window.TryGetProperty("tabs", out var tabs) || tabs.ValueKind != JsonValueKind.Array) continue;
            foreach (var tab in tabs.EnumerateArray())
            {
                if (!tab.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) continue;
                var count = entries.GetArrayLength();
                if (count == 0) continue;
                // "index" is 1-based and points at the entry currently shown.
                var index = tab.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n - 1 : count - 1;
                var entry = entries[Math.Clamp(index, 0, count - 1)];
                var url = entry.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (url == null) continue;
                result.Add(new SessionTab(url, entry.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""));
            }
        }
        return result;
    }

    /// <summary>Mozilla LZ4 container: "mozLz40\0", uint32 decompressed size, one raw LZ4 block.</summary>
    internal static byte[] MozLz4Decode(ReadOnlySpan<byte> data)
    {
        const int MaxSize = 512 * 1024 * 1024;
        if (data.Length < 12 || !data[..8].SequenceEqual("mozLz40\0"u8)) throw new InvalidDataException("not a mozLz4 file");
        var size = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (size is < 0 or > MaxSize) throw new InvalidDataException("bad decompressed size");
        return Lz4BlockDecode(data[12..], size);
    }

    internal static byte[] Lz4BlockDecode(ReadOnlySpan<byte> src, int outputSize)
    {
        var dst = new byte[outputSize];
        int s = 0, d = 0;
        try
        {
            while (s < src.Length)
            {
                int token = src[s++];
                var literals = token >> 4;
                if (literals == 15)
                {
                    byte b;
                    do { b = src[s++]; literals += b; } while (b == 255);
                }
                src.Slice(s, literals).CopyTo(dst.AsSpan(d));
                s += literals;
                d += literals;
                if (s >= src.Length) break; // the last sequence is literals only

                var offset = src[s] | (src[s + 1] << 8);
                s += 2;
                var match = token & 15;
                if (match == 15)
                {
                    byte b;
                    do { b = src[s++]; match += b; } while (b == 255);
                }
                match += 4;
                if (offset == 0 || offset > d || d + match > dst.Length) throw new InvalidDataException("corrupt LZ4 block");
                // Byte-by-byte on purpose: matches may overlap their own output (run-length style).
                for (var k = 0; k < match; k++) dst[d + k] = dst[d - offset + k];
                d += match;
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("corrupt LZ4 block", ex);
        }
        return d == dst.Length ? dst : dst[..d];
    }
}
