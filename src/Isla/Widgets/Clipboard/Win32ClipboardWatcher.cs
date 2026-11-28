using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfClipboard = System.Windows.Clipboard; // our namespace is also called "Clipboard"

namespace Isla.Widgets.Clipboard;

/// <summary>
/// Listens for clipboard changes with Win32's AddClipboardFormatListener.
/// Windows then sends WM_CLIPBOARDUPDATE to a window of ours on every copy,
/// whichever app made it and whether or not Isla has focus.
/// <para>
/// It owns a tiny invisible "message-only" window (parent HWND_MESSAGE) just to
/// receive that message, so it doesn't depend on the island window existing.
/// </para>
/// </summary>
public sealed class Win32ClipboardWatcher : IClipboardAccess, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxImageBytes = 5 * 1024 * 1024;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private readonly ErrorLog log;
    private readonly HwndSource window;

    public Win32ClipboardWatcher(ErrorLog log)
    {
        this.log = log;
        window = new HwndSource(new HwndSourceParameters("IslaClipboard")
        {
            ParentWindow = HWND_MESSAGE,
            WindowStyle = 0,
        });
        window.AddHook(WndProc);
        if (!AddClipboardFormatListener(window.Handle))
        {
            log.Append(new InvalidOperationException($"AddClipboardFormatListener failed: {Marshal.GetLastWin32Error()}"));
        }
    }

    public event EventHandler<ClipContent>? Copied;

    public void SetText(string text) => Retry(() => WpfClipboard.SetText(text));

    public void SetImage(byte[] png) => Retry(() =>
    {
        using var stream = new MemoryStream(png);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        WpfClipboard.SetImage(decoder.Frames[0]);
    });

    public void Dispose()
    {
        RemoveClipboardFormatListener(window.Handle);
        window.RemoveHook(WndProc);
        window.Dispose();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            // Read a moment later: the copying app may still be adding formats.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, ReadClipboard);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ReadClipboard()
    {
        ClipContent? content = null;
        Retry(() =>
        {
            var data = WpfClipboard.GetDataObject();
            if (data is null)
            {
                return;
            }

            var formats = data.GetFormats();
            byte[]? canInclude = null;
            if (formats.Contains(ClipboardFormats.CanIncludeInHistory)
                && data.GetData(ClipboardFormats.CanIncludeInHistory) is MemoryStream ms)
            {
                canInclude = ms.ToArray();
            }
            if (ClipboardFormats.ShouldIgnore(formats, canInclude))
            {
                return; // e.g. a password manager copy: never recorded
            }

            if (WpfClipboard.ContainsText())
            {
                content = new ClipContent(WpfClipboard.GetText(), null);
            }
            else if (WpfClipboard.ContainsImage() && WpfClipboard.GetImage() is { } image)
            {
                var png = EncodePng(image);
                if (png is not null)
                {
                    content = new ClipContent(null, png);
                }
            }
        });

        if (content is not null)
        {
            Copied?.Invoke(this, content);
        }
    }

    private static byte[]? EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.Length <= MaxImageBytes ? stream.ToArray() : null; // huge images are skipped
    }

    /// <summary>
    /// The clipboard is shared by every app; while another app holds it, calls
    /// fail with a COMException. Try a few times, then give up quietly (logged).
    /// </summary>
    private void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is COMException or ExternalException)
            {
                if (attempt >= 3)
                {
                    log.Append(ex);
                    return;
                }
                Thread.Sleep(50);
            }
            catch (Exception ex) when (ex is OutOfMemoryException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                log.Append(ex); // odd formats or giant images: skip this copy
                return;
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
