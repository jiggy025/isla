using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Isla.Widgets.Clipboard;

/// <summary>One row in the clipboard list.</summary>
public sealed class ClipItemViewModel : ObservableObject
{
    private const int PreviewLength = 200;

    public ClipItemViewModel(ClipContent content, DateTimeOffset copiedAt, ImageSource? thumbnail)
    {
        Content = content;
        copiedAtValue = copiedAt;
        Thumbnail = thumbnail;
        Preview = content.IsImage ? "Image" : MakePreview(content.Text ?? "");
    }

    public ClipContent Content { get; }
    public bool IsImage => Content.IsImage;
    public ImageSource? Thumbnail { get; }

    /// <summary>One line, at most ~200 characters; the full text stays in <see cref="Content"/>.</summary>
    public string Preview { get; }

    private DateTimeOffset copiedAtValue;
    public DateTimeOffset CopiedAt { get => copiedAtValue; set => SetProperty(ref copiedAtValue, value); }

    private bool isPinned;
    public bool IsPinned { get => isPinned; set => SetProperty(ref isPinned, value); }

    private static string MakePreview(string text)
    {
        var oneLine = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
        return oneLine.Length > PreviewLength ? oneLine[..PreviewLength] + "…" : oneLine;
    }
}
