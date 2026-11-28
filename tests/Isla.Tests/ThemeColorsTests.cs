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
}
