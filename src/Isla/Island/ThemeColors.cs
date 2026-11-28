using System.Globalization;
using System.Windows.Media;

namespace Isla.Island;

/// <summary>The island's colours: parsing typed hex values (more in Task 3).</summary>
public static class ThemeColors
{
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
