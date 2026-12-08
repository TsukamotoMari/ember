using Ember.Core;

namespace Ember.Services;

public sealed class Bookmark
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>Folder path for display, e.g. "Opera GX / Bookmarks bar / Games". Empty for Ember's own bookmarks.</summary>
    public string Folder { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Second line in lists: folder for imported bookmarks, otherwise the URL.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Subtitle => Folder.Length > 0 ? Folder : Url;
}

public sealed class BookmarkService
{
    private const string FileName = "bookmarks.json";
    private readonly List<Bookmark> _items = JsonStore.Load<List<Bookmark>>(FileName);

    public event EventHandler? Changed;

    public IReadOnlyList<Bookmark> Items => _items;

    public bool IsBookmarked(string url) => _items.Any(b => b.Url == url);

    /// <summary>Adds or removes a bookmark for the URL. Returns true if it is now bookmarked.</summary>
    public bool Toggle(string url, string title)
    {
        var existing = _items.FirstOrDefault(b => b.Url == url);
        if (existing != null) _items.Remove(existing);
        else _items.Add(new Bookmark { Url = url, Title = string.IsNullOrWhiteSpace(title) ? url : title });
        Save();
        return existing == null;
    }

    /// <summary>Adds web bookmarks whose URL isn't bookmarked yet. Saves once. Returns (added, already present).</summary>
    public (int Added, int AlreadyPresent) Import(IEnumerable<Bookmark> bookmarks)
    {
        var known = _items.Select(b => b.Url).ToHashSet();
        int added = 0, present = 0;
        foreach (var b in bookmarks)
        {
            if (!IsWebUrl(b.Url)) continue;
            if (!known.Add(b.Url))
            {
                present++;
                continue;
            }
            _items.Add(new Bookmark
            {
                Url = b.Url,
                Title = string.IsNullOrWhiteSpace(b.Title) ? b.Url : b.Title,
                Folder = b.Folder,
                AddedUtc = b.AddedUtc,
            });
            added++;
        }
        if (added > 0) Save();
        return (added, present);
    }

    // Only http(s): skips javascript: bookmarklets and browser-internal pages that can't work here.
    private static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    public void Remove(Bookmark bookmark)
    {
        if (_items.Remove(bookmark)) Save();
    }

    public IEnumerable<Bookmark> Search(string query, int max) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : _items.Where(b => b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || b.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || b.Folder.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(max);

    private void Save()
    {
        JsonStore.Save(FileName, _items);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
