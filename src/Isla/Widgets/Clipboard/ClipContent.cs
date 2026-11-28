namespace Isla.Widgets.Clipboard;

/// <summary>One thing that was copied: either text or a PNG image (exactly one is set).</summary>
public sealed record ClipContent(string? Text, byte[]? ImagePng)
{
    public bool IsImage => ImagePng is not null;

    /// <summary>Same text, or byte-for-byte the same image.</summary>
    public bool SameAs(ClipContent other) =>
        IsImage
            ? other.ImagePng is not null && ImagePng!.AsSpan().SequenceEqual(other.ImagePng)
            : other.Text is not null && Text == other.Text;
}

/// <summary>The system clipboard, as Isla needs it. Fakeable in tests.</summary>
public interface IClipboardAccess
{
    /// <summary>Raised (on the UI thread) after anything is copied, including by Isla itself.</summary>
    event EventHandler<ClipContent>? Copied;

    void SetText(string text);
    void SetImage(byte[] png);
}

/// <summary>Saves the pinned items between runs.</summary>
public interface IPinStore
{
    IReadOnlyList<ClipContent> Load();
    void Save(IReadOnlyList<ClipContent> pins);
}
