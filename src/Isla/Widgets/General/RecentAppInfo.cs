using System.Windows.Media;

namespace Isla.Widgets.General;

/// <summary>
/// Snapshot of a recently focused desktop application window.
/// </summary>
public sealed record RecentAppInfo(
    IntPtr Hwnd,
    string ExecutablePath,
    string ProcessName,
    string DisplayName,
    string WindowTitle,
    DateTimeOffset LastFocusedAt,
    ImageSource? Icon);
