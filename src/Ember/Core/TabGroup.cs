namespace Ember.Core;

/// <summary>A named, colored set of adjacent tabs that can be collapsed into a single chip.</summary>
public sealed class TabGroup : ObservableObject
{
    /// <summary>Group colors (name, hex). Readable as chip backgrounds with white text on the dark theme.</summary>
    public static IReadOnlyList<(string Name, string Hex)> Palette { get; } =
    [
        ("Grey", "#6B6B7A"), ("Blue", "#3B82F6"), ("Red", "#EF4444"), ("Yellow", "#CA8A04"), ("Green", "#16A34A"),
        ("Pink", "#DB2777"), ("Purple", "#9333EA"), ("Cyan", "#0891B2"), ("Orange", "#EA580C"),
    ];

    private string _name = "";
    private string _color = Palette[1].Hex;
    private bool _isCollapsed;

    public string Name { get => _name; set => Set(ref _name, value ?? ""); }

    /// <summary>"#RRGGBB"; WPF converts it to a brush in bindings.</summary>
    public string Color { get => _color; set => Set(ref _color, value); }

    public bool IsCollapsed { get => _isCollapsed; set => Set(ref _isCollapsed, value); }

    /// <summary>The palette color least used by <paramref name="existing"/>, so new groups look distinct.</summary>
    public static string NextColor(IEnumerable<TabGroup> existing)
    {
        var used = existing.GroupBy(g => g.Color).ToDictionary(g => g.Key, g => g.Count());
        return Palette.Skip(1).Concat(Palette.Take(1)).OrderBy(p => used.GetValueOrDefault(p.Hex)).First().Hex;
    }

    /// <summary>
    /// Enforces the strip's invariants after any change and refreshes the per-tab display flags:
    /// pinned tabs are never grouped, and a group's tabs are contiguous (a tab separated from its
    /// group's first run leaves the group). Returns the groups that still have tabs.
    /// </summary>
    internal static HashSet<TabGroup> Normalize(IList<BrowserTab> tabs)
    {
        var finished = new HashSet<TabGroup>();
        var live = new HashSet<TabGroup>();
        TabGroup? current = null;
        foreach (var tab in tabs)
        {
            if (tab.IsPinned) tab.Group = null;
            if (tab.Group != current && current != null) finished.Add(current);
            if (tab.Group is { } g && finished.Contains(g)) tab.Group = null;

            tab.IsGroupStart = tab.Group != null && tab.Group != current;
            current = tab.Group;
            if (current != null) live.Add(current);
            tab.IsInCollapsedGroup = current?.IsCollapsed == true;
        }
        return live;
    }
}
