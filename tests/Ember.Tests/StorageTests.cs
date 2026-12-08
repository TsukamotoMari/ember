using Ember.Services;

namespace Ember.Tests;

// Services persist to EMBER_HOME, which TestSetup points at a temp folder.
public class StorageTests
{
    [Fact]
    public void History_import_merges_and_reports_only_new_entries()
    {
        var history = new HistoryService();
        history.Clear();
        history.Add("https://a.test/", "A");
        var old = DateTime.UtcNow.AddDays(-30);

        var (added, merged) = history.Import(
        [
            new HistoryEntry { Url = "https://a.test/", Title = "A2", VisitCount = 9, LastVisitUtc = old },
            new HistoryEntry { Url = "https://b.test/", Title = "B", VisitCount = 2, LastVisitUtc = old },
            new HistoryEntry { Url = "javascript:alert(1)", Title = "x", LastVisitUtc = old },
            new HistoryEntry { Url = "chrome://settings", Title = "x", LastVisitUtc = old },
        ]);

        Assert.Equal((1, 1), (added, merged));
        var a = history.Entries.Single(e => e.Url == "https://a.test/");
        Assert.Equal(9, a.VisitCount);                       // max of both
        Assert.True(a.LastVisitUtc > old);                     // keeps the later visit
        Assert.Equal("https://a.test/", history.Entries[0].Url); // newest first
    }

    [Fact]
    public void Bookmark_import_skips_duplicates_and_non_web_urls()
    {
        var bookmarks = new BookmarkService();
        foreach (var b in bookmarks.Items.ToList()) bookmarks.Remove(b);
        bookmarks.Toggle("https://mine.test/", "Mine");

        var (added, present) = bookmarks.Import(
        [
            new Bookmark { Url = "https://mine.test/", Title = "dup" },
            new Bookmark { Url = "https://new.test/", Title = "", Folder = "Opera GX / Bar" },
            new Bookmark { Url = "https://new.test/", Title = "dup in batch" },
            new Bookmark { Url = "javascript:void(0)", Title = "bookmarklet" },
        ]);

        Assert.Equal((1, 2), (added, present));
        var imported = bookmarks.Items.Single(b => b.Url == "https://new.test/");
        Assert.Equal("https://new.test/", imported.Title); // blank title falls back to URL
        Assert.Equal("Opera GX / Bar", imported.Subtitle);
    }
}
