using System.Windows.Media;
using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class AlbumAccentColorTests
{
    private static readonly Color BlackPill = Color.FromRgb(0x0E, 0x0E, 0x0E);
    private static readonly Color LightPill = Color.FromRgb(0xF2, 0xF2, 0xF2);

    private static byte[] SolidBgra(Color c, int pixelCount = 64)
    {
        var bytes = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            bytes[i * 4] = c.B;
            bytes[i * 4 + 1] = c.G;
            bytes[i * 4 + 2] = c.R;
            bytes[i * 4 + 3] = c.A;
        }
        return bytes;
    }

    [Fact]
    public void Vibrant_green_cover_extracts_greenish_accent()
    {
        var pixels = SolidBgra(Color.FromRgb(0x1D, 0xB9, 0x54));

        var accent = AlbumAccentColor.TryExtract(pixels, 64, BlackPill);

        Assert.NotNull(accent);
        Assert.True(accent.Value.G > accent.Value.R && accent.Value.G > accent.Value.B);
        Assert.True(AlbumAccentColor.ContrastRatio(accent.Value, BlackPill) >= 4.5);
    }

    [Fact]
    public void Monochrome_gray_and_transparent_art_return_null()
    {
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Color.FromRgb(0x80, 0x80, 0x80)), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Colors.White), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Colors.Black), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract(SolidBgra(Color.FromArgb(0, 255, 0, 0)), 64, BlackPill));
        Assert.Null(AlbumAccentColor.TryExtract([], 0, BlackPill));
    }

    [Fact]
    public void Dark_saturated_art_is_lifted_for_contrast_on_dark_pill()
    {
        var darkBlue = Color.FromRgb(0x10, 0x1A, 0x60);

        var accent = AlbumAccentColor.TryExtract(SolidBgra(darkBlue), 64, BlackPill);

        Assert.NotNull(accent);
        Assert.True(
            AlbumAccentColor.ContrastRatio(accent.Value, BlackPill) >= 4.5,
            $"Expected >= 4.5 contrast against dark pill, got {AlbumAccentColor.ContrastRatio(accent.Value, BlackPill):F2}");
    }

    [Fact]
    public void Bright_saturated_art_is_darkened_for_contrast_on_light_pill()
    {
        var brightYellow = Color.FromRgb(0xFF, 0xEE, 0x44);

        var accent = AlbumAccentColor.TryExtract(SolidBgra(brightYellow), 64, LightPill);

        Assert.NotNull(accent);
        Assert.True(
            AlbumAccentColor.ContrastRatio(accent.Value, LightPill) >= 4.5,
            $"Expected >= 4.5 contrast against light pill, got {AlbumAccentColor.ContrastRatio(accent.Value, LightPill):F2}");
    }
}
