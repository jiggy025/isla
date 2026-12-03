using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Isla.Island;

/// <summary>A named colour pair offered in the settings window.</summary>
public sealed record ColorPreset(string Name, string Background, string Text);

/// <summary>
/// The island's colours. Every view uses four shared brushes (via DynamicResource),
/// so replacing them here recolours the whole island instantly:
/// <list type="bullet">
/// <item><c>IslaBackground</c>: the pill.</item>
/// <item><c>IslaForeground</c>: text and icons.</item>
/// <item><c>IslaSubtle</c>: the text colour, faint (hover fills).</item>
/// <item><c>IslaTrack</c>: the text colour, a bit stronger (slider tracks).</item>
/// </list>
/// </summary>
public static class ThemeColors
{
    public static IReadOnlyList<ColorPreset> Presets { get; } =
    [
        new("Black", "#FF0E0E0E", "#FFFFFFFF"),
        new("Graphite", "#FF2B2B2E", "#FFFFFFFF"),
        new("Navy", "#FF14213D", "#FFFFFFFF"),
        new("Forest", "#FF1E3A2F", "#FFFFFFFF"),
        new("Plum", "#FF3B1F3A", "#FFFFFFFF"),
        new("Light", "#FFF2F2F2", "#FF111111"),
    ];

    /// <summary>The least opacity a theme colour may have (128 of 255, i.e. 50%).</summary>
    public const byte MinimumAlpha = 0x80;

    /// <summary>
    /// Like <see cref="TryParse"/>, but also rejects mostly-transparent colours:
    /// a see-through pill would be invisible AND let clicks through it (see the
    /// layered-window note in IslandWindow.xaml), leaving no way back to Settings.
    /// </summary>
    public static bool TryParseUsable(string? text, out Color color) =>
        TryParse(text, out color) && color.A >= MinimumAlpha;

    /// <summary>
    /// White text on dark backgrounds, near-black on light ones, using the
    /// standard "relative luminance" formula (how bright a colour looks to us:
    /// green counts most, blue least).
    /// </summary>
    public static Color AutoText(Color background)
    {
        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        var luminance = 0.2126 * Linear(background.R) + 0.7152 * Linear(background.G) + 0.0722 * Linear(background.B);
        return luminance > 0.5 ? Color.FromRgb(0x11, 0x11, 0x11) : Colors.White;
    }

    /// <summary>Replaces the shared theme brushes in <paramref name="resources"/>.</summary>
    public static void Apply(ResourceDictionary resources, Color background, Color text)
    {
        var opaqueBg = Color.FromRgb(background.R, background.G, background.B);
        var isLight = AutoText(opaqueBg) != Colors.White;

        resources["IslaBackground"] = Frozen(background);
        resources["IslaForeground"] = Frozen(text);
        resources["IslaSubtle"] = Frozen(Color.FromArgb(0x22, text.R, text.G, text.B));
        resources["IslaTrack"] = Frozen(Color.FromArgb(0x44, text.R, text.G, text.B));

        resources["IslaSurfaceBackground"] = Frozen(opaqueBg);
        resources["IslaSurfaceCard"] = Frozen(isLight
            ? Blend(opaqueBg, Colors.White, 0.85)
            : Blend(opaqueBg, Colors.White, 0.055));
        resources["IslaSurfaceInput"] = Frozen(isLight
            ? Colors.White
            : Blend(opaqueBg, Colors.White, 0.095));
        resources["IslaSurfacePopup"] = Frozen(isLight
            ? Colors.White
            : Blend(opaqueBg, Colors.White, 0.075));
        resources["IslaSurfaceFooter"] = Frozen(isLight
            ? Blend(opaqueBg, Colors.Black, 0.03)
            : Blend(opaqueBg, Colors.Black, 0.14));
        resources["IslaBorder"] = Frozen(Color.FromArgb(0x1C, text.R, text.G, text.B));
        resources["IslaBorderStrong"] = Frozen(Color.FromArgb(0x30, text.R, text.G, text.B));
        resources["IslaMuted"] = Frozen(Color.FromArgb(0x88, text.R, text.G, text.B));
        resources["IslaHover"] = Frozen(Color.FromArgb(0x18, text.R, text.G, text.B));
        resources["IslaError"] = Frozen(isLight
            ? Color.FromRgb(0xC6, 0x28, 0x28)
            : Color.FromRgb(0xFF, 0x8A, 0x80));
    }

    private static Color Blend(Color baseColor, Color tint, double amount) => Color.FromRgb(
        (byte)Math.Round(baseColor.R + (tint.R - baseColor.R) * amount),
        (byte)Math.Round(baseColor.G + (tint.G - baseColor.G) * amount),
        (byte)Math.Round(baseColor.B + (tint.B - baseColor.B) * amount));

    // Frozen brushes are immutable, so WPF can share them cheaply across views.
    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Accepts only "#RRGGBB" or "#AARRGGBB" (spaces trimmed, any case). Named
    /// colours like "blue" are rejected on purpose: one clear format is easier
    /// to explain in the settings window and to validate.
    /// </summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        var t = text?.Trim();
        if (t is null || t.Length is not (7 or 9) || t[0] != '#'
            || !uint.TryParse(t.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        if (t.Length == 7)
        {
            value |= 0xFF000000; // no alpha given: fully opaque
        }
        color = Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }
}
