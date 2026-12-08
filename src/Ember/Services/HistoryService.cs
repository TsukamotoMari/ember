using System.Windows.Threading;
using Ember.Core;

namespace Ember.Services;

public sealed class HistoryEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime LastVisitUtc { get; set; }
    public int VisitCount { get; set; }
}

/// <summary>Most-recent-first browsing history, capped and saved with a debounce.</summary>
public sealed class HistoryService
{
    private const string FileName = "history.json";
    private const int MaxEntries = 10_000;

    private readonly List<HistoryEntry> _entries;
    private readonly Dictionary<string, HistoryEntry> _byUrl;
    private readonly DispatcherTimer _saveTimer;

    public HistoryService()
    {
        _entries = JsonStore.Load<List<HistoryEntry>>(FileName);
        _byUrl = _entries.GroupBy(e => e.Url).ToDictionary(g => g.Key, g => g.First());
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _saveTimer.Tick += (_, _) => Flush();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<HistoryEntry> Entries => _entries;

    public void Add(string url, string title)
    {
        if (string.IsNullOrEmpty(url) || BrowserTab.IsNewTab(url) || url.StartsWith("about:")) return;
        if (_byUrl.TryGetValue(url, out var entry))
        {
            _entries.Remove(entry);
        }
        else
        {
            entry = new HistoryEntry { Url = url };
            _byUrl[url] = entry;
        }
        entry.Title = string.IsNullOrWhiteSpace(title) ? url : title;
        entry.LastVisitUtc = DateTime.UtcNow;
        entry.VisitCount++;
        _entries.Insert(0, entry);

        if (_entries.Count > MaxEntries)
        {
            var oldest = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            _byUrl.Remove(oldest.Url);
        }
        Touch();
    }

    public void UpdateTitle(string url, string title)
    {
        if (_byUrl.TryGetValue(url, out var entry) && !string.IsNullOrWhiteSpace(title) && entry.Title != title)
        {
            entry.Title = title;
            Touch();
        }
    }

    public void Remove(HistoryEntry entry)
    {
        if (_entries.Remove(entry)) _byUrl.Remove(entry.Url);
        Touch();
    }

    public void Clear()
    {
        _entries.Clear();
        _byUrl.Clear();
        Touch();
    }

    /// <summary>Address-bar suggestions: substring match on URL/title, ranked by host-prefix match, visits, recency.</summary>
    public IEnumerable<HistoryEntry> Search(string query, int max)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        query = query.Trim();
        return _entries
            .Where(e => e.Url.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || e.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => HostStartsWith(e.Url, query) ? 1 : 0)
            .ThenByDescending(e => e.VisitCount)
            .ThenByDescending(e => e.LastVisitUtc)
            .Take(max);
    }

    private static bool HostStartsWith(string url, string query) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Host.StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || u.Host.StartsWith("www." + query, StringComparison.OrdinalIgnoreCase));

    private void Touch()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Flush()
    {
        _saveTimer.Stop();
        JsonStore.Save(FileName, _entries);
    }
}
