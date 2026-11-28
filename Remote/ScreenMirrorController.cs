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

    private static readonly Lazy<ImageCodecInfo?> JpegCodec = new(() =>
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid));

    public static IReadOnlyList<ScreenDisplayDto> GetActiveDisplays()
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            return EnumeratePhysicalDisplays();
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    public static bool TryGetVirtualDesktopBounds(out int left, out int top, out int width, out int height)
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            left = GetSystemMetrics(76);   // SM_XVIRTUALSCREEN
            top = GetSystemMetrics(77);    // SM_YVIRTUALSCREEN
            width = GetSystemMetrics(78);  // SM_CXVIRTUALSCREEN
            height = GetSystemMetrics(79); // SM_CYVIRTUALSCREEN
            return width > 0 && height > 0;
        }
        finally
        {
            ExitPerMonitorV2(prevDpi);
        }
    }

    public static bool TryResolvePixelPoint(int monitorIndex, double normX, double normY, out int pixelX, out int pixelY, out int virtualLeft, out int virtualTop, out int virtualWidth, out int virtualHeight)
    {
        IntPtr prevDpi = EnterPerMonitorV2();
        try
        {
            var displays = EnumeratePhysicalDisplays();
            virtualLeft = GetSystemMetrics(76);
            virtualTop = GetSystemMetrics(77);
            virtualWidth = GetSystemMetrics(78);
            virtualHeight = GetSystemMetrics(79);

            if (displays.Count == 0 || virtualWidth <= 0 || virtualHeight <= 0)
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
            var displays = EnumeratePhysicalDisplays();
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

            using var rawBitmap = new Bitmap(display.Width, display.Height, PixelFormat.Format32bppRgb);
            using (var rawGraphics = Graphics.FromImage(rawBitmap))
            {
                rawGraphics.CopyFromScreen(
                    display.Left,
                    display.Top,
                    0,
                    0,
                    new Size(display.Width, display.Height),
                    CopyPixelOperation.SourceCopy
                );
            }

            using var scaled = new Bitmap(outW, outH, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawImage(rawBitmap, 0, 0, outW, outH);

                bool cursorVisible = TryGetCursorPosition(out int curX, out int curY);
                bool cursorOnScreen = cursorVisible &&
                    curX >= display.Left && curX < display.Left + display.Width &&
                    curY >= display.Top && curY < display.Top + display.Height;

                float mappedCursorX = cursorOnScreen
                    ? (float)((curX - display.Left) * (outW / (double)display.Width))
                    : -100f;
                float mappedCursorY = cursorOnScreen
                    ? (float)((curY - display.Top) * (outH / (double)display.Height))
                    : -100f;

                if (cursorOnScreen)
                {
                    DrawCrispCursor(g, mappedCursorX, mappedCursorY);
                }

                ulong signature = ComputeBitmapSignature(scaled, cursorOnScreen, (int)mappedCursorX, (int)mappedCursorY);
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

                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, safeQuality);
                using var ms = new MemoryStream();
                scaled.Save(ms, codec, ep);
                byte[] jpeg = ms.ToArray();

                byte[] packet = new byte[8 + jpeg.Length];
                packet[0] = (byte)'L';
                packet[1] = (byte)'S';
                packet[2] = (byte)'C';
                packet[3] = (byte)'N';
                packet[4] = (byte)Math.Clamp(display.Index, 0, 255);
                packet[5] = (byte)Math.Clamp(displays.Count, 1, 255);
                packet[6] = (byte)(cursorOnScreen ? 1 : 0);
                packet[7] = 0;
                Buffer.BlockCopy(jpeg, 0, packet, 8, jpeg.Length);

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
        // High-contrast pointer sized cleanly for mobile viewing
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
            byte[] rowBuf = new byte[byteWidth];
            int stepY = Math.Max(1, bmp.Height / 28);

            for (int y = 0; y < bmp.Height; y += stepY)
            {
                IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowPtr, rowBuf, 0, byteWidth);
                for (int x = 0; x + 2 < byteWidth; x += 69)
                {
                    uint pixel = (uint)(rowBuf[x] | (rowBuf[x + 1] << 8) | (rowBuf[x + 2] << 16));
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
}
