using Isla.Widgets.Clipboard;

namespace Isla.Tests;

public class ClipboardFormatsTests
{
    // Password managers mark their copies with these so history tools skip them.
    [Fact]
    public void Sensitive_formats_are_ignored()
    {
        Assert.True(ClipboardFormats.ShouldIgnore(["UnicodeText", "ExcludeClipboardContentFromMonitorProcessing"], null));
        Assert.True(ClipboardFormats.ShouldIgnore(["UnicodeText", "Clipboard Viewer Ignore"], null));
        Assert.True(ClipboardFormats.ShouldIgnore(["UnicodeText", "CanIncludeInClipboardHistory"], [0, 0, 0, 0]));
    }

    [Fact]
    public void Normal_formats_are_kept() =>
        Assert.False(ClipboardFormats.ShouldIgnore(["UnicodeText", "Text", "Locale"], null));

    [Fact]
    public void CanIncludeInHistory_1_is_kept() =>
        Assert.False(ClipboardFormats.ShouldIgnore(["UnicodeText", "CanIncludeInClipboardHistory"], [1, 0, 0, 0]));
}
