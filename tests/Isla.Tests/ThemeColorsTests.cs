using System.Windows.Media;
using Isla.Island;

namespace Isla.Tests;

public class ThemeColorsTests
{
    [Fact]
    public void Parses_6_and_8_digit_hex()
    {
        Assert.True(ThemeColors.TryParse("#14213D", out var navy));
        Assert.Equal(Color.FromArgb(0xFF, 0x14, 0x21, 0x3D), navy);

        Assert.True(ThemeColors.TryParse("  #80ffffff ", out var halfWhite));
        Assert.Equal(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF), halfWhite);
    }

    [Theory]
    [InlineData("#12")]
    [InlineData("blue")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("#GGGGGG")]
    [InlineData("12345678")]
    public void Invalid_hex_is_rejected(string? text) =>
        Assert.False(ThemeColors.TryParse(text, out _));

    // Review fix: a see-through pill is invisible AND click-through (no way back to Settings).
    [Fact]
    public void Mostly_transparent_colours_are_not_usable()
    {
        Assert.False(ThemeColors.TryParseUsable("#00112233", out _));
        Assert.False(ThemeColors.TryParseUsable("#7F112233", out _));
        Assert.True(ThemeColors.TryParseUsable("#80112233", out _));
        Assert.True(ThemeColors.TryParseUsable("#112233", out _));
    }

    [Fact]
    public void AutoText_is_dark_on_light_and_white_on_dark()
    {
        Assert.Equal(Color.FromArgb(0xFF, 0x11, 0x11, 0x11), ThemeColors.AutoText(Color.FromRgb(0xF2, 0xF2, 0xF2)));
        Assert.Equal(Colors.White, ThemeColors.AutoText(Color.FromRgb(0x14, 0x21, 0x3D)));
    }

    [Fact]
    public void Presets_are_valid_and_light_has_dark_text()
    {
        Assert.All(ThemeColors.Presets, p =>
        {
            Assert.True(ThemeColors.TryParse(p.Background, out _), p.Name);
            Assert.True(ThemeColors.TryParse(p.Text, out _), p.Name);
        });
        Assert.Equal("#FF111111", ThemeColors.Presets.Single(p => p.Name == "Light").Text);
    }

    [Fact]
    public void Apply_sets_four_frozen_brushes_with_alpha()
    {
        var resources = new System.Windows.ResourceDictionary();

        ThemeColors.Apply(resources, Color.FromRgb(0x14, 0x21, 0x3D), Colors.White);

        var bg = Assert.IsType<SolidColorBrush>(resources["IslaBackground"]);
        var fg = Assert.IsType<SolidColorBrush>(resources["IslaForeground"]);
        var subtle = Assert.IsType<SolidColorBrush>(resources["IslaSubtle"]);
        var track = Assert.IsType<SolidColorBrush>(resources["IslaTrack"]);
        Assert.Equal(Color.FromRgb(0x14, 0x21, 0x3D), bg.Color);
        Assert.Equal(Colors.White, fg.Color);
        Assert.Equal(0x22, subtle.Color.A);
        Assert.Equal(0x44, track.Color.A);
        Assert.True(bg.IsFrozen && fg.IsFrozen && subtle.IsFrozen && track.IsFrozen);
    }
}
