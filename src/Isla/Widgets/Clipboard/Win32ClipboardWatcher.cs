using System.Runtime.InteropServices;
using System.Windows;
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
/// <para>
/// Keeping the UI responsive: WPF's clipboard calls already retry internally
/// while another app holds the clipboard, so there's no extra sleeping here.
/// Huge images are rejected by pixel count before any work, and PNG encoding
/// runs on a background thread.
/// </para>
/// </summary>
public sealed class Win32ClipboardWatcher : IClipboardAccess, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxImageBytes = 5 * 1024 * 1024;
    private const long MaxImagePixels = 16_000_000; // ~4K×4K; bigger screenshots are skipped
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private readonly ErrorLog log;
    private readonly HwndSource window;
    private readonly Dispatcher dispatcher;

    public Win32ClipboardWatcher(ErrorLog log)
    {
        this.log = log;
        dispatcher = Dispatcher.CurrentDispatcher;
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

    public void SetText(string text) => Try(() => WpfClipboard.SetText(text));

    public void SetImage(byte[] png) => Try(() =>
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
            dispatcher.BeginInvoke(DispatcherPriority.Background, ReadClipboard);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ReadClipboard() => Try(() =>
    {
        // One snapshot of the clipboard; everything below reads from it.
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

        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
        {
            if (text.Length <= ClipboardHistoryViewModel.MaxTextChars)
            {
                Copied?.Invoke(this, new ClipContent(text, null));
            }
            return;
        }

        if (WpfClipboard.ContainsImage() && WpfClipboard.GetImage() is { } image)
        {
            if ((long)image.PixelWidth * image.PixelHeight > MaxImagePixels)
            {
                return; // too big to be worth encoding and keeping
            }

            // Freeze makes the bitmap read-only, which lets another thread use it.
            image.Freeze();
            Task.Run(() => EncodePng(image)).ContinueWith(
                t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion && t.Result is { } png)
                    {
                        Copied?.Invoke(this, new ClipContent(null, png));
                    }
                    else if (t.Exception is not null)
                    {
                        log.Append(t.Exception.GetBaseException());
                    }
                },
                TaskScheduler.FromCurrentSynchronizationContext()); // back on the UI thread
        }
    });

    private static byte[]? EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.Length <= MaxImageBytes ? stream.ToArray() : null;
    }

    /// <summary>One attempt (WPF already retries internally); failures are logged, never thrown.</summary>
    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is COMException or ExternalException or OutOfMemoryException
                                       or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            log.Append(ex);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
