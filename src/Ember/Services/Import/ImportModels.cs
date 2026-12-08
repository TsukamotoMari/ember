namespace Ember.Services.Import;

public enum ImportFormat
{
    /// <summary>Chrome-family profile: "Bookmarks" JSON + "History" SQLite (Opera GX, Edge, Chrome, Brave, Vivaldi).</summary>
    Chromium,
    /// <summary>Firefox profile: places.sqlite holds both bookmarks and history.</summary>
    Firefox,
}

/// <summary>One importable browser profile found on this PC.</summary>
/// <param name="Browser">Display name, e.g. "Opera GX".</param>
/// <param name="Profile">Profile display name, e.g. "Default" or "Work".</param>
/// <param name="ProfilePath">Folder containing the profile's data files.</param>
public sealed record ImportSource(string Browser, string Profile, string ProfilePath, ImportFormat Format)
{
    public string DisplayName => $"{Browser} ({Profile})";
    /// <summary>Stable key for remembering the user's last choice.</summary>
    public string Id => $"{Browser}|{ProfilePath}";
}

/// <summary>What to do with the other browser's open tabs.</summary>
public enum TabImportMode
{
    /// <summary>Add them as tabs that load when first clicked (no memory cost until then).</summary>
    OpenAsTabs,
    /// <summary>Save them as bookmarks in a folder like "Opera GX / Open tabs (Dec 8)".</summary>
    BookmarkFolder,
}

/// <param name="Tabs">Import the tabs that were open in the other browser's most recent session.</param>
public sealed record ImportOptions(bool Bookmarks = true, bool History = true, bool Tabs = false,
    TabImportMode TabMode = TabImportMode.OpenAsTabs);

/// <param name="TabsOpened">Tabs added to the tab strip (OpenAsTabs).</param>
/// <param name="TabsBookmarked">Tabs saved as bookmarks (BookmarkFolder, or OpenAsTabs overflow past the safe tab count).</param>
/// <param name="Warnings">Non-fatal problems the user should see, e.g. "History is in use and couldn't be read".</param>
public sealed record ImportResult(
    int BookmarksAdded,
    int BookmarksAlreadyPresent,
    int HistoryAdded,
    int HistoryMerged,
    IReadOnlyList<string> Warnings,
    int TabsOpened = 0,
    int TabsBookmarked = 0);

/// <summary>Progress text for the UI, e.g. "Reading Opera GX history...".</summary>
public delegate void ImportProgress(string message);
