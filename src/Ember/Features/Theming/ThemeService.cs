using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Ember.Core;

namespace Ember.Features.Theming;

public sealed record AccentPreset(string Name, string Hex);

/// <summary>Swaps the accent brushes in the application resources; every DynamicResource user repaints.</summary>
public static class ThemeService
{
    public static IReadOnlyList<AccentPreset> Presets { get; } =
    [
        new("Ember", "#FF4D2E"),
        new("Ultraviolet", "#9D5CFF"),
        new("Hyper Pink", "#FF2E88"),
        new("Ice Cyan", "#12C4E8"),
        new("Acid Green", "#3DDC5A"),
        new("Gold Rush", "#F2A900"),
        new("Cobalt", "#3D7BFF"),
        new("Crimson", "#E5173F"),
        new("Mint", "#1FD6A8"),
        new("Frost", "#9AA7C7"),
    ];

    public static event EventHandler? Changed;

    public static string CurrentHex { get; private set; } = Presets[0].Hex;

    public static void Apply(string? hex)
    {
        if (!TryParse(hex, out var color)) TryParse(Presets[0].Hex, out color);
        CurrentHex = ToHex(color);

        var accent = new SolidColorBrush(color);
        accent.Freeze();
        var soft = new SolidColorBrush(Color.FromArgb(0x33, color.R, color.G, color.B));
        soft.Freeze();

        // Entries set directly on Application.Resources win over the merged Theme.xaml dictionary.
        Application.Current.Resources["Ember.Accent"] = accent;
        Application.Current.Resources["Ember.AccentSoft"] = soft;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Accepts "#RRGGBB" or "RRGGBB".</summary>
    public static bool TryParse(string? hex, out Color color)
    {
        color = default;
        var text = hex?.Trim().TrimStart('#');
        if (text is not { Length: 6 } || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return false;
        color = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static void ApplyAndSave(EmberSettings settings, string hex)
    {
        Apply(hex);
        settings.AccentColor = CurrentHex;
        settings.Save();
    }
}
