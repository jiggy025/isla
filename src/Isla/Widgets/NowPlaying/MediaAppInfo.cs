using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Isla.Widgets.NowPlaying;

/// <summary>The playing app's proper name and icon; either may be null when unknown.</summary>
public sealed record MediaAppInfo(string? DisplayName, ImageSource? Icon);

/// <summary>
/// Asks Windows for a media app's name and icon, the way the Start menu's app list does:
/// the id Windows reports for a media session ("MSEdge", "Chrome", Store "package!app")
/// is an app id, so <c>shell:AppsFolder\&lt;id&gt;</c> names that app. Ids that are just an
/// exe name ("Spotify.exe") fall back to the icon of the running program.
/// Uses COM interop: calling Windows shell objects through interfaces declared below.
/// </summary>
public static class ShellMediaAppLookup
{
    private const int IconSize = 96; // the art box is ~110 px; the views shrink it further

    /// <summary>Never throws; null when Windows knows nothing about the app.</summary>
    public static MediaAppInfo? Lookup(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        try
        {
            if (TryCreateItem(@"shell:AppsFolder\" + appId) is { } appItem)
            {
                return new MediaAppInfo(DisplayNameOf(appItem), IconOf(appItem));
            }

            if (appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && RunningExePath(appId[..^4]) is { } exePath
                && TryCreateItem(exePath) is { } exeItem)
            {
                return new MediaAppInfo(null, IconOf(exeItem)); // keep the short name, e.g. "Spotify"
            }
        }
        catch (Exception)
        {
            // A "never throws" boundary on purpose: it runs on the UI thread in the middle of a
            // media update, and an icon is never worth breaking Now Playing for (e.g. a
            // Win32Exception listing processes, an out-of-memory bitmap).
        }

        return null;
    }

    private static IShellItem? TryCreateItem(string parsingName)
    {
        var iid = typeof(IShellItem).GUID;
        return SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var item) == 0 ? item : null;
    }

    private static string? DisplayNameOf(IShellItem item)
    {
        if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out var ptr) != 0 || ptr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var name = Marshal.PtrToStringUni(ptr);
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr); // the shell allocated it; we must free it
        }
    }

    private static ImageSource? IconOf(IShellItem item)
    {
        if (item is not IShellItemImageFactory factory
            || factory.GetImage(new SIZE { cx = IconSize, cy = IconSize }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out var hBitmap) != 0
            || hBitmap == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ToBitmapSource(hBitmap);
        }
        finally
        {
            DeleteObject(hBitmap); // native handles must be freed by hand
        }
    }

    /// <summary>
    /// Copies the shell's 32-bit bitmap pixels straight into a WPF image. Not
    /// Imaging.CreateBitmapSourceFromHBitmap: that drops the transparency, so icons
    /// would sit on a black square.
    /// </summary>
    private static BitmapSource? ToBitmapSource(IntPtr hBitmap)
    {
        if (GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out var bmp) == 0 || bmp.bmBits == IntPtr.Zero || bmp.bmBitsPixel != 32)
        {
            return null;
        }

        var stride = bmp.bmWidthBytes;
        var pixels = new byte[stride * bmp.bmHeight];
        Marshal.Copy(bmp.bmBits, pixels, 0, pixels.Length);

        // DIB sections are stored bottom row first: flip to top row first.
        var flipped = new byte[pixels.Length];
        for (var row = 0; row < bmp.bmHeight; row++)
        {
            Buffer.BlockCopy(pixels, row * stride, flipped, (bmp.bmHeight - 1 - row) * stride, stride);
        }

        // Bgra32 = straight alpha, which is what the shell hands back (measured: colour values
        // exceed alpha on edge pixels). Pbgra32 would make anti-aliased edges glow too bright.
        var source = BitmapSource.Create(bmp.bmWidth, bmp.bmHeight, 96, 96, PixelFormats.Bgra32, null, flipped, stride);
        source.Freeze(); // frozen = immutable, cheaper for WPF to render
        return source;
    }

    private static string? RunningExePath(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { Length: > 0 } path)
                    {
                        return path;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Access denied (elevated app) or it just exited: try the next one.
                }
            }
        }

        return null;
    }

    private const int SIGDN_NORMALDISPLAY = 0;
    private const int SIIGBF_BIGGERSIZEOK = 0x1;
    private const int SIIGBF_ICONONLY = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    // COM interfaces, declared method-by-method in vtable order (only the ones we call are used).
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(int sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
