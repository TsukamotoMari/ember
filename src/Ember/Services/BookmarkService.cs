using Ember.Core;

namespace Ember.Services;

public sealed class Bookmark
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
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

    public void Remove(Bookmark bookmark)
    {
        if (_items.Remove(bookmark)) Save();
    }

    public IEnumerable<Bookmark> Search(string query, int max) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : _items.Where(b => b.Url.Contains(query, StringComparison.OrdinalIgnoreCase)
                             || b.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(max);

    private void Save()
    {
        JsonStore.Save(FileName, _items);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
