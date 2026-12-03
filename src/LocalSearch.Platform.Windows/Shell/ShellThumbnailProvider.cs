using System.Runtime.InteropServices;
using LocalSearch.Core;
using LocalSearch.Core.Imaging;

namespace LocalSearch.Platform.Windows.Shell;

/// <summary>
/// Thumbnails from the Windows shell (video frames, Office/PDF previews, PSD...) via
/// IShellItemImageFactory, on STA threads. Returns null when the OS has no real thumbnail (we never
/// want generic file-type icons).
/// </summary>
public sealed partial class ShellThumbnailProvider : IShellThumbnailProvider, IDisposable
{
    private readonly StaWorker _sta = new(2, "shell-thumbs");

    public Task<PixelBuffer?> GetThumbnailAsync(string path, int size, CancellationToken cancellationToken) =>
        _sta.RunAsync(() => GetThumbnail(path, size), cancellationToken);

    private static PixelBuffer? GetThumbnail(string path, int size)
    {
        if (path.Length >= 260)
        {
            return null; // the shell namespace doesn't handle long paths reliably
        }

        var iid = typeof(IShellItemImageFactory).GUID;
        var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var obj);
        if (hr < 0 || obj is not IShellItemImageFactory factory)
        {
            return null;
        }

        try
        {
            hr = factory.GetImage(new NativeSize { Cx = size, Cy = size }, SIIGBF.ThumbnailOnly | SIIGBF.BiggerSizeOk, out var hbitmap);
            if (hr < 0 || hbitmap == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return HBitmapToPixels(hbitmap, size);
            }
            finally
            {
                DeleteObject(hbitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    private static PixelBuffer? HBitmapToPixels(IntPtr hbitmap, int maxSide)
    {
        var bm = default(BITMAP);
        if (GetObjectW(hbitmap, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.Width <= 0 || bm.Height <= 0)
        {
            return null;
        }

        var w = bm.Width;
        var h = Math.Abs(bm.Height);
        var info = new BITMAPINFO
        {
            Header = new BITMAPINFOHEADER
            {
                Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                Width = w,
                Height = -h, // top-down
                Planes = 1,
                BitCount = 32,
                Compression = 0,
            },
        };
        var pixels = new byte[w * h * 4];
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            var lines = GetDIBits(hdc, hbitmap, 0, (uint)h, pixels, ref info, 0);
            if (lines == 0)
            {
                return null;
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }

        // Shell bitmaps often carry no alpha (all zero): force opaque. Otherwise composite on white.
        var anyAlpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                anyAlpha = true;
                break;
            }
        }

        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (!anyAlpha)
            {
                pixels[i + 3] = 255;
                continue;
            }

            var inv = 255 - pixels[i + 3];
            pixels[i] = (byte)Math.Min(255, pixels[i] + inv);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + inv);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + inv);
            pixels[i + 3] = 255;
        }

        _ = maxSide;
        return new PixelBuffer(w, h, pixels);
    }

    public void Dispose() => _sta.Dispose();

    [Flags]
    private enum SIIGBF
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER Header;
        public uint Colors;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    private static extern int GetObjectW(IntPtr h, int c, ref BITMAP pv);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFO bmi, uint usage);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
}
