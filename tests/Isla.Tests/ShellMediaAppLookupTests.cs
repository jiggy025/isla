using System.Windows.Media;
using System.Windows.Media.Imaging;
using Isla.Widgets.NowPlaying;

namespace Isla.Tests;

public class ShellMediaAppLookupTests
{
    [Fact]
    public void Icon_uses_straight_alpha_like_the_shell_bitmap()
    {
        // Needs a Windows shell with Edge (every supported Windows has it). The shell hands
        // back straight (non-premultiplied) alpha: reading it as Pbgra32 gives bright fringes.
        var icon = ShellMediaAppLookup.Lookup("MSEdge")?.Icon as BitmapSource;

        Assert.NotNull(icon);
        Assert.Equal(PixelFormats.Bgra32, icon.Format);
    }

    [Fact]
    public void Unknown_app_is_null_not_an_exception() =>
        Assert.Null(ShellMediaAppLookup.Lookup("Definitely.Not.An.App!Nope"));
}
