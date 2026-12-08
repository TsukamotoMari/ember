using System.IO;
using System.Windows.Threading;

namespace Ember.Core;

/// <summary>One regular window in the saved session. Tabs are URLs; the first <see cref="PinnedCount"/> are pinned.</summary>
public sealed class SavedWindow
{
    public List<string> Tabs { get; set; } = new();
    public int PinnedCount { get; set; }
    public int ActiveIndex { get; set; }
    // Null when unknown (JSON can't hold NaN).
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    public List<SavedGroup> Groups { get; set; } = new();
    /// <summary>Per tab: index into <see cref="Groups"/>, or -1. Empty when no tab is grouped.</summary>
    public List<int> TabGroups { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasBounds => Left is { } l && double.IsFinite(l) && Top is { } t && double.IsFinite(t)
        && double.IsFinite(Width) && double.IsFinite(Height) && Width >= 200 && Height >= 150;
}

public sealed class SavedGroup
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public bool Collapsed { get; set; }
}

/// <summary>A regular (non-private) browser window whose tabs belong in the session.</summary>
public interface ISessionWindow
{
    SavedWindow Capture();
}

/// <summary>
/// The tabs of every open regular window, saved to session.json a moment after anything changes, so a
/// crash or a Windows logoff loses at most a couple of seconds. Closing one of several windows drops it
/// from the session (like Chrome); closing the last one keeps it so it comes back next time.
/// UI thread only.
/// </summary>
public static class SessionStore
{
    private const string FileName = "session.json";
    private static readonly List<ISessionWindow> Windows = new();
    private static DispatcherTimer? _debounce;
    private static bool _frozen;

    /// <summary>The saved windows, migrating the single-window list older versions kept in settings.json.</summary>
    public static List<SavedWindow> Load(EmberSettings settings)
    {
        var path = Path.Combine(Paths.Data, FileName);
        List<SavedWindow> session;
        if (File.Exists(path)) session = Sanitize(JsonStore.Load<List<SavedWindow>>(FileName));
        else
        {
            session = Sanitize(Migrate(settings));
            if (session.Count > 0) JsonStore.Save(FileName, session);
        }
        // Always, not just when migrating: a run that migrated may have exited before settings.json was saved.
#pragma warning disable CS0618
        settings.SavedTabs = null!; // null + WhenWritingDefault: dropped from settings.json on the next save
        settings.SavedPinnedCount = 0;
#pragma warning restore CS0618
        return session;
    }

    internal static List<SavedWindow> Migrate(EmberSettings settings)
    {
#pragma warning disable CS0618 // reading the legacy fields is the point
        if (settings.SavedTabs is not { Count: > 0 }) return new();
        var window = new SavedWindow { Tabs = settings.SavedTabs.ToList(), PinnedCount = settings.SavedPinnedCount };
#pragma warning restore CS0618
        return [window];
    }

    /// <summary>Drops empty windows and clamps indexes: the file is ours, but may be from an older or crashed run.</summary>
    internal static List<SavedWindow> Sanitize(List<SavedWindow> windows)
    {
        var result = new List<SavedWindow>();
        foreach (var w in windows)
        {
            var groups = w.TabGroups ?? new();
            var kept = (w.Tabs ?? new()).Select((url, i) => (url, g: i < groups.Count ? groups[i] : -1))
                .Where(x => !string.IsNullOrWhiteSpace(x.url)).ToList();
            w.Tabs = kept.Select(x => x.url).ToList();
            w.Groups ??= new();
            w.Groups = w.Groups.Select(g => g ?? new SavedGroup()).ToList();
            foreach (var g in w.Groups)
                if (!TabGroup.Palette.Any(p => p.Hex == g.Color)) g.Color = TabGroup.Palette[1].Hex; // only our own colors
            w.TabGroups = kept.Any(x => x.g >= 0) ? kept.Select(x => x.g >= 0 && x.g < w.Groups.Count ? x.g : -1).ToList() : new();
            if (w.Tabs.Count == 0) continue;
            w.PinnedCount = Math.Clamp(w.PinnedCount, 0, w.Tabs.Count);
            w.ActiveIndex = Math.Clamp(w.ActiveIndex, 0, w.Tabs.Count - 1);
            result.Add(w);
        }
        return result;
    }

    public static void Register(ISessionWindow window)
    {
        if (Windows.Contains(window)) return;
        Windows.Add(window);
        MarkDirty();
    }

    /// <summary>Something in a window changed (tabs, URL, pin, active tab); saves shortly.</summary>
    public static void MarkDirty()
    {
        if (_frozen) return;
        if (_debounce == null)
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _debounce.Tick += (_, _) => SaveNow();
        }
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>
    /// A window is closing. If other regular windows remain it leaves the session; if it's the last one the
    /// session keeps it, so the browser reopens with these tabs.
    /// </summary>
    public static void WindowClosing(ISessionWindow window)
    {
        if (!Windows.Contains(window)) return;
        if (Windows.Count > 1) Windows.Remove(window);
        SaveNow();
        Windows.Remove(window);
    }

    /// <summary>Windows is logging off or shutting down: save everything once and ignore the window-by-window teardown.</summary>
    public static void Freeze()
    {
        SaveNow();
        _frozen = true;
    }

    public static void SaveNow()
    {
        _debounce?.Stop();
        if (_frozen) return;
        try
        {
            JsonStore.Save(FileName, Windows.Select(w => w.Capture()).Where(w => w.Tabs.Count > 0).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Saving the session failed", ex);
        }
    }
}
