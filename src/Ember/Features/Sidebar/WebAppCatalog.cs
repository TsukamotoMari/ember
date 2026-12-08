namespace Ember.Features.Sidebar;

/// <param name="Glyph">Segoe Fluent Icons code point.</param>
public sealed record WebApp(string Id, string Name, string Url, string Glyph, double Width);

public static class WebAppCatalog
{
    public static IReadOnlyList<WebApp> All { get; } =
    [
        new("discord", "Discord", "https://discord.com/app", "", 560),
        new("whatsapp", "WhatsApp", "https://web.whatsapp.com/", "", 520),
        new("telegram", "Telegram", "https://web.telegram.org/", "", 440),
        new("messenger", "Messenger", "https://www.messenger.com/", "", 440),
        new("instagram", "Instagram", "https://www.instagram.com/", "", 440),
        new("x", "X", "https://x.com/home", "", 440),
        new("spotify", "Spotify", "https://open.spotify.com/", "", 460),
        new("twitch", "Twitch", "https://www.twitch.tv/", "", 460),
        new("ytmusic", "YouTube Music", "https://music.youtube.com/", "", 460),
    ];
}
