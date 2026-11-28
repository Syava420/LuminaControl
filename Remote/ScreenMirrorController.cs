using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace LuminaControl.Remote;

public sealed record ScreenDisplayDto(
    int Index,
    string DeviceName,
    string Name,
    bool IsPrimary,
    int Left,
    int Top,
    int Width,
    int Height
);

public sealed class ScreenCaptureFrame
{
    public byte[] Packet { get; init; } = [];
    public byte[] JpegBytes { get; init; } = [];
    public ScreenDisplayDto? Display { get; init; }
    public int DisplayCount { get; init; }
    public bool Unchanged { get; init; }
    public string? Error { get; init; }
}

public static class ScreenMirrorController
{
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);
    private const int EnumCurrentSettings = -1;
    private const uint CursorShowing = 0x00000001;
    private const uint MonitorInfoPrimary = 1;
    private const int StretchHalftone = 4;
    private const uint SrcCopy = 0x00CC0020;

    private static readonly Lazy<ImageCodecInfo?> JpegCodec = new(() =>
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid));

    private static readonly object CacheSync = new();
    private static List<ScreenDisplayDto>? _cachedDisplays;
    private static int _cachedMonitorCount = -1;

    private static readonly object BufferSync = new();
    private static Bitmap? _reusableBitmap;
    private static MemoryStream? _reusableStream;
    private static byte[]? _reusableRowBuf;

    public static void InvalidateDisplayCache()
    {
        lock (CacheSync)
        {
            _cachedDisplays = null;
            _cachedMonitorCount = -1;
        }
    }

    public static IReadOnlyList<ScreenDisplayDto> GetActiveDisplays()
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            return GetOrRefreshDisplays();
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    public static bool TryGetCursorPhysicalPosition(out int x, out int y)
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            return TryGetCursorPosition(out x, out y);
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    public static bool TryResolvePixelPoint(int monitorIndex, double normX, double normY, out int pixelX, out int pixelY)
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            var displays = GetOrRefreshDisplays();
            if (displays.Count == 0)
            {
                pixelX = 0;
                pixelY = 0;
                return false;
            }

            int idx = Math.Clamp(monitorIndex, 0, displays.Count - 1);
            var target = displays[idx];
            double cx = Math.Clamp(normX, 0.0, 1.0);
            double cy = Math.Clamp(normY, 0.0, 1.0);

            pixelX = target.Left + (int)Math.Round(cx * Math.Max(1, target.Width - 1));
            pixelY = target.Top + (int)Math.Round(cy * Math.Max(1, target.Height - 1));
            return true;
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    public static ScreenCaptureFrame CaptureFrame(
        int monitorIndex,
        int maxWidth,
        int quality,
        ref ulong lastSignature,
        bool forceEncode = false)
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            var displays = GetOrRefreshDisplays();
            if (displays.Count == 0)
            {
                return new ScreenCaptureFrame { Error = "Активные экраны не найдены." };
            }

            int idx = Math.Clamp(monitorIndex, 0, displays.Count - 1);
            var display = displays[idx];
            int safeMaxWidth = Math.Clamp(maxWidth, 480, 1600);
            long safeQuality = Math.Clamp(quality, 30, 88);

            int outW = Math.Min(display.Width, safeMaxWidth);
            int outH = Math.Max(1, (int)Math.Round(display.Height * (outW / (double)display.Width)));

            lock (BufferSync)
            {
                if (_reusableBitmap == null || _reusableBitmap.Width != outW || _reusableBitmap.Height != outH)
                {
                    _reusableBitmap?.Dispose();
                    _reusableBitmap = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
                }

                bool cursorVisible;
                bool cursorOnScreen;
                float mappedCursorX;
                float mappedCursorY;

                using (var g = Graphics.FromImage(_reusableBitmap))
                {
                    IntPtr screenDc = GetDC(IntPtr.Zero);
                    if (screenDc == IntPtr.Zero)
                    {
                        return new ScreenCaptureFrame { Error = "Экран недоступен (GetDC вернул 0)." };
                    }

                    IntPtr destDc = IntPtr.Zero;
                    try
                    {
                        destDc = g.GetHdc();
                        SetStretchBltMode(destDc, StretchHalftone);
                        SetBrushOrgEx(destDc, 0, 0, IntPtr.Zero);

                        if (!StretchBlt(
                                destDc, 0, 0, outW, outH,
                                screenDc, display.Left, display.Top, display.Width, display.Height,
                                SrcCopy))
                        {
                            int err = Marshal.GetLastWin32Error();
                            throw new Win32Exception(err);
                        }
                    }
                    finally
                    {
                        if (destDc != IntPtr.Zero)
                        {
                            try { g.ReleaseHdc(destDc); } catch { }
                        }
                        ReleaseDC(IntPtr.Zero, screenDc);
                    }

                    cursorVisible = TryGetCursorPosition(out int curX, out int curY);
                    cursorOnScreen = cursorVisible &&
                        curX >= display.Left && curX < display.Left + display.Width &&
                        curY >= display.Top && curY < display.Top + display.Height;

                    mappedCursorX = cursorOnScreen
                        ? (float)((curX - display.Left) * (outW / (double)display.Width))
                        : -100f;
                    mappedCursorY = cursorOnScreen
                        ? (float)((curY - display.Top) * (outH / (double)display.Height))
                        : -100f;

                    if (cursorOnScreen)
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        DrawCrispCursor(g, mappedCursorX, mappedCursorY);
                    }
                }

                ulong signature = ComputeBitmapSignature(_reusableBitmap, cursorOnScreen, (int)mappedCursorX, (int)mappedCursorY);
                if (!forceEncode && signature == lastSignature)
                {
                    return new ScreenCaptureFrame
                    {
                        Display = display,
                        DisplayCount = displays.Count,
                        Unchanged = true
                    };
                }
                lastSignature = signature;

                ImageCodecInfo? codec = JpegCodec.Value;
                if (codec == null)
                {
                    return new ScreenCaptureFrame { Error = "JPEG encoder unavailable." };
                }

                _reusableStream ??= new MemoryStream(64 * 1024);
                _reusableStream.Position = 0;
                _reusableStream.SetLength(0);

                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, safeQuality);
                _reusableBitmap.Save(_reusableStream, codec, ep);

                int jpegLen = (int)_reusableStream.Length;
                byte[] jpeg = new byte[jpegLen];
                Buffer.BlockCopy(_reusableStream.GetBuffer(), 0, jpeg, 0, jpegLen);

                byte[] packet = new byte[8 + jpegLen];
                packet[0] = (byte)'L';
                packet[1] = (byte)'S';
                packet[2] = (byte)'C';
                packet[3] = (byte)'N';
                packet[4] = (byte)Math.Clamp(display.Index, 0, 255);
                packet[5] = (byte)Math.Clamp(displays.Count, 1, 255);
                packet[6] = (byte)(cursorOnScreen ? 1 : 0);
                packet[7] = 0;
                Buffer.BlockCopy(jpeg, 0, packet, 8, jpegLen);

                return new ScreenCaptureFrame
                {
                    Packet = packet,
                    JpegBytes = jpeg,
                    Display = display,
                    DisplayCount = displays.Count
                };
            }
        }
        catch (Win32Exception ex)
        {
            return new ScreenCaptureFrame
            {
                Error = $"Экран недоступен ({ex.Message}). Возможно экран погашен или открыт экран блокировки."
            };
        }
        catch (Exception ex)
        {
            Logger.Log($"ScreenMirrorController: CaptureFrame error: {ex.Message}");
            return new ScreenCaptureFrame { Error = ex.Message };
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    private static List<ScreenDisplayDto> GetOrRefreshDisplays()
    {
        int currentCount = GetSystemMetrics(80); // SM_CMONITORS
        lock (CacheSync)
        {
            if (_cachedDisplays != null && _cachedDisplays.Count > 0 && _cachedMonitorCount == currentCount)
            {
                return _cachedDisplays;
            }
        }

        List<ScreenDisplayDto> fresh = EnumeratePhysicalDisplays();
        lock (CacheSync)
        {
            _cachedDisplays = fresh;
            _cachedMonitorCount = currentCount;
        }
        return fresh;
    }

    private static List<ScreenDisplayDto> EnumeratePhysicalDisplays()
    {
        var raw = new List<(string DeviceName, bool IsPrimary, int Left, int Top, int Width, int Height)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMon, ref mi) || string.IsNullOrWhiteSpace(mi.szDevice))
                return true;

            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(mi.szDevice, EnumCurrentSettings, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
            {
                bool isPrimary = (mi.dwFlags & MonitorInfoPrimary) != 0;
                raw.Add((mi.szDevice, isPrimary, dm.dmPositionX, dm.dmPositionY, dm.dmPelsWidth, dm.dmPelsHeight));
            }
            return true;
        }, IntPtr.Zero);

        var ordered = raw
            .OrderBy(d => d.IsPrimary ? 0 : 1)
            .ThenBy(d => d.Left)
            .ThenBy(d => d.Top)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<ScreenDisplayDto>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var d = ordered[i];
            bool isInternal = DisplayTopologyController.IsInternalDisplayDevice(d.DeviceName);
            string label = ordered.Count == 1
                ? (isInternal ? "Ноут" : "Монитор")
                : (isInternal ? "Ноут" : $"Экран {i + 1}");

            result.Add(new ScreenDisplayDto(i, d.DeviceName, label, d.IsPrimary, d.Left, d.Top, d.Width, d.Height));
        }
        return result;
    }

    private static void DrawCrispCursor(Graphics g, float x, float y)
    {
        PointF[] arrow =
        [
            new PointF(x, y),
            new PointF(x, y + 17f),
            new PointF(x + 4.4f, y + 13.2f),
            new PointF(x + 7.4f, y + 19.2f),
            new PointF(x + 9.8f, y + 18.0f),
            new PointF(x + 6.9f, y + 12.1f),
            new PointF(x + 12.2f, y + 12.1f)
        ];

        using var haloPen = new Pen(Color.FromArgb(145, 99, 102, 241), 2.2f);
        g.DrawEllipse(haloPen, x - 5f, y - 5f, 10f, 10f);

        using var outlinePen = new Pen(Color.FromArgb(235, 16, 18, 22), 2.2f)
        {
            LineJoin = LineJoin.Round
        };
        using var fillBrush = new SolidBrush(Color.White);
        g.DrawPolygon(outlinePen, arrow);
        g.FillPolygon(fillBrush, arrow);
    }

    private static ulong ComputeBitmapSignature(Bitmap bmp, bool cursorVisible, int curX, int curY)
    {
        ulong hash = 14695981039346656037UL;
        hash ^= cursorVisible ? 1UL : 0UL;
        hash *= 1099511628211UL;
        hash ^= (ulong)(uint)(curX & 0xFFFF);
        hash *= 1099511628211UL;
        hash ^= (ulong)(uint)(curY & 0xFFFF);
        hash *= 1099511628211UL;

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int byteWidth = bmp.Width * 3;
            if (_reusableRowBuf == null || _reusableRowBuf.Length < byteWidth)
            {
                _reusableRowBuf = new byte[byteWidth];
            }

            int stepY = Math.Max(1, bmp.Height / 28);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowPtr, _reusableRowBuf, 0, byteWidth);
                for (int x = 0; x + 2 < byteWidth; x += 69)
                {
                    uint pixel = (uint)(_reusableRowBuf[x] | (_reusableRowBuf[x + 1] << 8) | (_reusableRowBuf[x + 2] << 16));
                    hash ^= pixel;
                    hash *= 1099511628211UL;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return hash;
    }

    private static bool TryGetCursorPosition(out int x, out int y)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (GetCursorInfo(out ci) && (ci.flags & CursorShowing) != 0)
        {
            x = ci.ptScreenPos.X;
            y = ci.ptScreenPos.Y;
            return true;
        }
        if (GetCursorPos(out POINT pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = 0;
        y = 0;
        return false;
    }

    private static IntPtr EnterPerMonitorV2()
    {
        try { return SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2); }
        catch { return IntPtr.Zero; }
    }

    private static void ExitPerMonitorV2(IntPtr previous)
    {
        if (previous != IntPtr.Zero)
        {
            try { SetThreadDpiAwarenessContext(previous); }
            catch { }
        }
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(out CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool StretchBlt(
        IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
}
