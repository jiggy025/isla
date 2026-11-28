namespace Isla.Widgets.Clipboard;

/// <summary>
/// Decides whether a copy must stay out of history. Password managers (and
/// Windows' own Win+V history) agree on these marker formats.
/// </summary>
public static class ClipboardFormats
{
    public const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    public const string ViewerIgnore = "Clipboard Viewer Ignore";
    public const string CanIncludeInHistory = "CanIncludeInClipboardHistory";

    /// <param name="formatNames">Every format name on the clipboard right now.</param>
    /// <param name="canIncludeInHistory">The raw data of <see cref="CanIncludeInHistory"/>, if present:
    /// a 4-byte DWORD where 0 means "don't keep this".</param>
    public static bool ShouldIgnore(IReadOnlyCollection<string> formatNames, byte[]? canIncludeInHistory)
    {
        if (formatNames.Contains(ExcludeFromMonitor) || formatNames.Contains(ViewerIgnore))
        {
            return true;
        }

        return formatNames.Contains(CanIncludeInHistory)
            && canIncludeInHistory is { Length: >= 4 }
            && BitConverter.ToInt32(canIncludeInHistory, 0) == 0;
    }
}
