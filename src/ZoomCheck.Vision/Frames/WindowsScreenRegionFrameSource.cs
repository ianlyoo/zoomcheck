using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ZoomCheck.Vision.Frames;

public readonly record struct ScreenRegion(int X, int Y, int Width, int Height)
{
    /// <summary>The frame size sent to the model: the region scaled down to <paramref name="maxWidth"/>, never up.</summary>
    public (int Width, int Height) ScaledTo(int maxWidth)
        => Width <= maxWidth ? (Width, Height) : (maxWidth, Math.Max(1, (int)Math.Round(Height * (double)maxWidth / Width)));
}

/// <summary>
/// Copies a rectangle of the operator's own Windows desktop with GDI and scales it down in the
/// same call. It only reads pixels: it never clicks, types, focuses or otherwise drives Zoom.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScreenRegionFrameSource : IFrameSource
{
    private readonly ScreenRegion _region;
    private readonly int _maxWidth;
    private readonly TimeProvider _clock;

    public WindowsScreenRegionFrameSource(ScreenRegion region, int maxWidth, TimeProvider clock)
    {
        if (region.Width < 64 || region.Height < 64 || region.Width > 16384 || region.Height > 16384)
        {
            throw new FrameSourceException("The screen region must be between 64 and 16384 pixels on each side.");
        }

        _region = region;
        _maxWidth = Math.Max(320, maxWidth);
        _clock = clock;
        Label = $"Screen {region.X},{region.Y} · {region.Width}×{region.Height}";
    }

    public string Kind => "screen";
    public string Label { get; }

    public static ScreenRegion PrimaryScreen()
        => InPhysicalPixels(() => new ScreenRegion(0, 0,
            NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN), NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN)));

    // Regions are physical pixels whatever the process's DPI awareness: measuring and copying share this thread context.
    private static T InPhysicalPixels<T>(Func<T> action)
    {
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            return action();
        }
        finally
        {
            if (previous != IntPtr.Zero) NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    public Task<VisionFrame> CaptureAsync(CancellationToken cancellationToken)
        => Task.Run(() => InPhysicalPixels(Capture), cancellationToken);

    private VisionFrame Capture()
    {
        var (width, height) = _region.ScaledTo(_maxWidth);
        var screen = NativeMethods.GetDC(IntPtr.Zero);
        var memory = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            if (screen == IntPtr.Zero)
            {
                throw new FrameSourceException("Windows did not provide a screen device context.");
            }

            memory = NativeMethods.CreateCompatibleDC(screen);
            bitmap = NativeMethods.CreateCompatibleBitmap(screen, width, height);
            if (memory == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                throw new FrameSourceException("Windows could not allocate a capture bitmap.");
            }

            previous = NativeMethods.SelectObject(memory, bitmap);
            NativeMethods.SetStretchBltMode(memory, NativeMethods.HALFTONE);
            NativeMethods.SetBrushOrgEx(memory, 0, 0, IntPtr.Zero);
            if (!NativeMethods.StretchBlt(memory, 0, 0, width, height, screen, _region.X, _region.Y, _region.Width, _region.Height,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
            {
                var error = Marshal.GetLastWin32Error();
                throw new FrameSourceException(error == NativeMethods.ERROR_ACCESS_DENIED
                    ? "Windows refused the screen copy: ZoomCheck must run in the signed-in desktop session, not as a service or over remote shell."
                    : $"Screen copy failed (Win32 error {error}).");
            }

            var info = new NativeMethods.BITMAPINFO
            {
                biSize = Marshal.SizeOf<NativeMethods.BITMAPINFO>(),
                biWidth = width,
                biHeight = -height, // negative: top-down rows
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
            };
            var pixels = new byte[width * height * 4];
            NativeMethods.SelectObject(memory, previous);
            previous = IntPtr.Zero;
            if (NativeMethods.GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) != height)
            {
                throw new FrameSourceException("Windows could not read the captured pixels.");
            }

            var png = PngEncoder.EncodeBgra(width, height, pixels, width * 4);
            Array.Clear(pixels);
            return new VisionFrame(png, "image/png", width, height, _clock.GetUtcNow());
        }
        finally
        {
            if (previous != IntPtr.Zero) NativeMethods.SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) NativeMethods.DeleteObject(bitmap);
            if (memory != IntPtr.Zero) NativeMethods.DeleteDC(memory);
            if (screen != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static class NativeMethods
    {
        public const int SM_CXSCREEN = 0;
        public const int SM_CYSCREEN = 1;
        public const int HALFTONE = 4;
        public const int SRCCOPY = 0x00CC0020;
        public const int CAPTUREBLT = 0x40000000;
        public const int ERROR_ACCESS_DENIED = 5;
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
            public int bmiColors;
        }

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr previous);
        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool StretchBlt(IntPtr dest, int xDest, int yDest, int wDest, int hDest,
            IntPtr src, int xSrc, int ySrc, int wSrc, int hSrc, int rop);
        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);
    }
}
