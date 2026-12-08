namespace Ember.Features.Mods;

/// <summary>A user's own CSS for some sites.</summary>
public sealed class UserMod
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Normalized host patterns; empty means every site.</summary>
    public List<string> Sites { get; set; } = [];
    public string Css { get; set; } = "";
}

/// <param name="TopFrameOnly">Not applied inside iframes.</param>
/// <param name="LightPagesOnly">Skipped on pages that are already dark.</param>
internal sealed record ModPreset(string Id, string Name, string Description, string[] Sites, string Css,
    bool TopFrameOnly = false, bool LightPagesOnly = false);

internal static class ModCatalog
{
    public static IReadOnlyList<ModPreset> Presets { get; } =
    [
        new("dark", "Dark everything", "Inverts light pages; pictures and video keep their colours.", [],
            """
            html { filter: invert(1) hue-rotate(180deg) !important; background: #fff !important; }
            img:not(picture > img), picture, video, canvas, iframe, embed, object, [style*="background-image"]
              { filter: invert(1) hue-rotate(180deg) !important; }
            [style*="background-image"] img, [style*="background-image"] video { filter: none !important; }
            :fullscreen, :fullscreen video { filter: none !important; }
            """,
            TopFrameOnly: true, LightPagesOnly: true),
        new("no-shorts", "Hide YouTube Shorts", "Removes the Shorts shelves, results and sidebar entry.", ["youtube.com"],
            """
            ytd-rich-shelf-renderer[is-shorts], ytd-reel-shelf-renderer, ytm-shorts-lockup-view-model,
            grid-shelf-view-model:has(a[href^="/shorts/"]),
            ytd-guide-entry-renderer:has(a[title="Shorts"]), ytd-mini-guide-entry-renderer[aria-label="Shorts"],
            ytd-video-renderer:has(a[href^="/shorts/"]), ytd-rich-item-renderer:has(a[href^="/shorts/"]),
            ytd-grid-video-renderer:has(a[href^="/shorts/"]) { display: none !important; }
            """),
        new("no-recommendations", "Hide YouTube recommendations", "No suggested videos beside or after what you're watching.", ["youtube.com"],
            """
            ytd-watch-flexy #related, .ytp-endscreen-content, .ytp-ce-element { display: none !important; }
            """),
        new("calm", "Stop animations", "Turns off page animations and transitions.", [],
            """
            *, *::before, *::after { animation-duration: 0.001s !important; animation-iteration-count: 1 !important;
              transition-duration: 0.001s !important; scroll-behavior: auto !important; }
            """),
    ];
}
