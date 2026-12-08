namespace Ember.Core;

/// <summary>Settings owned by the feature layer (see EmberSettings.cs for the core ones).</summary>
public partial class EmberSettings
{
    // Appearance
    public string AccentColor { get; set; } = "#FF4D2E";
    /// <summary>File name (not a path) inside %LOCALAPPDATA%\Ember\Wallpapers; empty = no wallpaper.</summary>
    public string WallpaperFile { get; set; } = "";
    /// <summary>How strongly the wallpaper is darkened behind new tab content, 0-90 percent.</summary>
    public int WallpaperDimPercent { get; set; } = 45;

    // Sounds
    public bool UiSoundsEnabled { get; set; } = true;
    public bool TypingSoundsEnabled { get; set; }
    public int SoundVolume { get; set; } = 40;

    // New tab page
    public bool NewTabShowSpeedDial { get; set; } = true;
    public bool NewTabShowNews { get; set; } = true;
    public bool NewTabShowDeals { get; set; } = true;
    public bool NewTabShowFreeGames { get; set; } = true;

    // Sidebar apps
    public List<string> SidebarApps { get; set; } = ["discord", "whatsapp", "telegram", "spotify", "twitch"];
    public bool SuspendSidebarApps { get; set; } = true;

    // Import: ImportSource.Id of the profile used last
    public string ImportLastSource { get; set; } = "";
    public bool ImportTabs { get; set; }
    /// <summary>True: save imported tabs as a bookmark folder. False: open them as unloaded tabs.</summary>
    public bool ImportTabsAsBookmarks { get; set; }

    // Panic button
    public bool PanicEnabled { get; set; } = true;
    public string PanicKey { get; set; } = "F9";
    /// <summary>When set, the panic button shows this page instead of minimizing.</summary>
    public string PanicSafeUrl { get; set; } = "";

    // Video and mods
    public bool VideoPipButton { get; set; } = true;
    public List<string> EnabledModPresets { get; set; } = [];
    public List<Ember.Features.Mods.UserMod> UserMods { get; set; } = [];

    // AI assistant
    public string AiModel { get; set; } = "claude-sonnet-5-5";
    /// <summary>Anthropic API key encrypted with DPAPI for the current Windows user (base64). Never plaintext.</summary>
    public string AiKeyProtected { get; set; } = "";
}
