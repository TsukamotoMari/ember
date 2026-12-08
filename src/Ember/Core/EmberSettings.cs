namespace Ember.Core;

/// <summary>
/// User settings persisted to settings.json. This is a partial class: feature code adds its own
/// properties in Features/Settings/EmberSettings.Features.cs so core and features don't collide.
/// </summary>
public partial class EmberSettings
{
    public static EmberSettings Current { get; } = JsonStore.Load<EmberSettings>("settings.json");

    public void Save() => JsonStore.Save("settings.json", this);

    // Browsing
    public string SearchUrl { get; set; } = "https://www.google.com/search?q={0}";
    public bool RestoreTabsOnStartup { get; set; } = true;
    // Legacy single-window session; read once by SessionStore.Migrate, now kept in session.json.
    [Obsolete("Use SessionStore")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public List<string> SavedTabs { get; set; } = new();
    [Obsolete("Use SessionStore")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int SavedPinnedCount { get; set; }
    public bool AdBlockEnabled { get; set; } = true;
    /// <summary>Check GitHub Releases once a day and offer updates (installed copies only).</summary>
    public bool AutoUpdate { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }

    // GX-style control
    public bool RamLimitEnabled { get; set; }
    public int RamLimitMb { get; set; } = 4096;
    /// <summary>Hard limit: discard (unload) background tabs when sleeping them isn't enough.</summary>
    public bool RamHardLimit { get; set; }
    public bool CpuLimitEnabled { get; set; }
    public int CpuLimitPercent { get; set; } = 50;
    public bool NetLimitEnabled { get; set; }
    /// <summary>Total download/upload budget in kilobytes per second, shared across awake tabs.</summary>
    public int NetLimitKBps { get; set; } = 2048;
    /// <summary>Put background tabs to sleep after this many idle minutes. 0 = never.</summary>
    public int TabSleepMinutes { get; set; } = 15;
}
