using System;
using System.Buffers.Binary;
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

public readonly record struct ScreenCropNorm(double X, double Y, double W, double H)
{
    public bool IsCropped => W > 0.02 && H > 0.02 && (W < 0.985 || H < 0.985 || X > 0.01 || Y > 0.01);
}

public sealed class ScreenCaptureFrame
{
    public byte[] Packet { get; init; } = [];
    public byte[] JpegBytes { get; init; } = [];
    public string ContentType { get; init; } = "image/jpeg";
    public ScreenDisplayDto? Display { get; init; }
    public int DisplayCount { get; init; }
    public bool Unchanged { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Захватывает экран ПК (полный кадр или 1:1 фрагмент при зуме) в JPEG (в движении) или PNG без потерь (в покое).
/// </summary>
public static class ScreenMirrorController
{
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);
    private const int EnumCurrentSettings = -1;
    private const uint CursorShowing = 0x00000001;
    private const uint MonitorInfoPrimary = 1;
    private const int StretchHalftone = 4;
    private const uint SrcCopy = 0x00CC0020;
    private const int MaxLosslessPngBytes = 1_800_000;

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
        bool forceEncode = false,
        ScreenCropNorm? crop = null,
        bool preferLossless = false)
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
            int safeMaxWidth = Math.Clamp(maxWidth, 480, 2560);
            long safeQuality = Math.Clamp(quality, 30, 96);

            ResolveSourceRegion(display, crop, out int srcLeft, out int srcTop, out int srcW, out int srcH,
                out double normX, out double normY, out double normW, out double normH);

            int outW = Math.Min(srcW, safeMaxWidth);
            int outH = Math.Max(1, (int)Math.Round(srcH * (outW / (double)srcW)));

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
                        if (outW == srcW && outH == srcH)
                        {
                            // Exact 1:1 native pixel copy avoids any GDI scaling softness.
                            if (!BitBlt(destDc, 0, 0, outW, outH, screenDc, srcLeft, srcTop, SrcCopy))
                            {
                                throw new Win32Exception(Marshal.GetLastWin32Error());
                            }
                        }
                        else
                        {
                            SetStretchBltMode(destDc, StretchHalftone);
                            SetBrushOrgEx(destDc, 0, 0, IntPtr.Zero);
                            if (!StretchBlt(
                                    destDc, 0, 0, outW, outH,
                                    screenDc, srcLeft, srcTop, srcW, srcH,
                                    SrcCopy))
                            {
                                throw new Win32Exception(Marshal.GetLastWin32Error());
                            }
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
                        curX >= srcLeft && curX < srcLeft + srcW &&
                        curY >= srcTop && curY < srcTop + srcH;

                    mappedCursorX = cursorOnScreen
                        ? (float)((curX - srcLeft) * (outW / (double)srcW))
                        : -100f;
                    mappedCursorY = cursorOnScreen
                        ? (float)((curY - srcTop) * (outH / (double)srcH))
                        : -100f;

                    if (cursorOnScreen)
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        DrawCrispCursor(g, mappedCursorX, mappedCursorY);
                    }
                }

                ulong signature = ComputeBitmapSignature(
                    _reusableBitmap, srcLeft, srcTop, srcW, srcH,
                    cursorOnScreen, (int)mappedCursorX, (int)mappedCursorY);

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

                _reusableStream ??= new MemoryStream(128 * 1024);
                byte formatFlag = EncodeFrameBitmap(_reusableBitmap, _reusableStream, codec, safeQuality, preferLossless);

                int imageLen = (int)_reusableStream.Length;
                byte[] imageBytes = new byte[imageLen];
                Buffer.BlockCopy(_reusableStream.GetBuffer(), 0, imageBytes, 0, imageLen);

                byte[] packet = BuildPacketHeader(
                    display.Index, displays.Count, cursorOnScreen, formatFlag,
                    normX, normY, normW, normH, imageLen);
                Buffer.BlockCopy(imageBytes, 0, packet, 16, imageLen);

                return new ScreenCaptureFrame
                {
                    Packet = packet,
                    JpegBytes = imageBytes,
                    ContentType = formatFlag == 1 ? "image/png" : "image/jpeg",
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

    private static byte EncodeFrameBitmap(Bitmap bmp, MemoryStream stream, ImageCodecInfo jpegCodec, long quality, bool preferLossless)
    {
        if (preferLossless)
        {
            stream.Position = 0;
            stream.SetLength(0);
            bmp.Save(stream, ImageFormat.Png);
            if (stream.Length > 0 && stream.Length <= MaxLosslessPngBytes)
            {
                return 1;
            }
        }

        long jpegQuality = preferLossless ? Math.Max(quality, 92) : quality;
        stream.Position = 0;
        stream.SetLength(0);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(Encoder.Quality, jpegQuality);
        bmp.Save(stream, jpegCodec, ep);
        return 0;
    }

    private static byte[] BuildPacketHeader(
        int displayIndex, int displayCount, bool cursorOnScreen, byte formatFlag,
        double normX, double normY, double normW, double normH, int payloadLength)
    {
        byte[] packet = new byte[16 + payloadLength];
        packet[0] = (byte)'L';
        packet[1] = (byte)'S';
        packet[2] = (byte)'C';
        packet[3] = (byte)'2';
        packet[4] = (byte)Math.Clamp(displayIndex, 0, 255);
        packet[5] = (byte)Math.Clamp(displayCount, 1, 255);
        packet[6] = (byte)(cursorOnScreen ? 1 : 0);
        packet[7] = formatFlag;

        ushort ux = (ushort)Math.Clamp((int)Math.Round(normX * 65535.0), 0, 65535);
        ushort uy = (ushort)Math.Clamp((int)Math.Round(normY * 65535.0), 0, 65535);
        ushort uw = (ushort)Math.Clamp((int)Math.Round(normW * 65535.0), 1, 65535);
        ushort uh = (ushort)Math.Clamp((int)Math.Round(normH * 65535.0), 1, 65535);

        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8, 2), ux);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(10, 2), uy);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(12, 2), uw);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14, 2), uh);
        return packet;
    }

    private static void ResolveSourceRegion(
        ScreenDisplayDto display,
        ScreenCropNorm? crop,
        out int srcLeft, out int srcTop, out int srcW, out int srcH,
        out double normX, out double normY, out double normW, out double normH)
    {
        if (crop is { IsCropped: true } c)
        {
            srcW = Math.Clamp((int)Math.Round(c.W * display.Width), Math.Min(240, display.Width), display.Width);
            srcH = Math.Clamp((int)Math.Round(c.H * display.Height), Math.Min(180, display.Height), display.Height);
            int relX = Math.Clamp((int)Math.Round(c.X * display.Width), 0, display.Width - srcW);
            int relY = Math.Clamp((int)Math.Round(c.Y * display.Height), 0, display.Height - srcH);

            srcLeft = display.Left + relX;
            srcTop = display.Top + relY;
            normX = relX / (double)display.Width;
            normY = relY / (double)display.Height;
            normW = srcW / (double)display.Width;
            normH = srcH / (double)display.Height;
            return;
        }

        srcLeft = display.Left;
        srcTop = display.Top;
        srcW = display.Width;
        srcH = display.Height;
        normX = 0.0;
        normY = 0.0;
        normW = 1.0;
        normH = 1.0;
    }

    private static List<ScreenDisplayDto> GetOrRefreshDisplays()
    {
        int currentCount = GetSystemMetrics(80);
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

    private static ulong ComputeBitmapSignature(
        Bitmap bmp, int srcLeft, int srcTop, int srcW, int srcH,
        bool cursorVisible, int curX, int curY)
    {
        ulong hash = 14695981039346656037UL;
        hash ^= (ulong)(uint)srcLeft; hash *= 1099511628211UL;
        hash ^= (ulong)(uint)srcTop; hash *= 1099511628211UL;
        hash ^= (ulong)(uint)srcW; hash *= 1099511628211UL;
        hash ^= (ulong)(uint)srcH; hash *= 1099511628211UL;
        hash ^= cursorVisible ? 1UL : 0UL; hash *= 1099511628211UL;
        hash ^= (ulong)(uint)(curX & 0xFFFF); hash *= 1099511628211UL;
        hash ^= (ulong)(uint)(curY & 0xFFFF); hash *= 1099511628211UL;

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int byteWidth = bmp.Width * 3;
            if (_reusableRowBuf == null || _reusableRowBuf.Length < byteWidth)
            {
                _reusableRowBuf = new byte[byteWidth];
            }

            int stepY = Math.Max(1, bmp.Height / 64);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowPtr, _reusableRowBuf, 0, byteWidth);
                for (int x = 0; x + 2 < byteWidth; x += 24)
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
    private static extern bool BitBlt(
        IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool StretchBlt(
        IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
}
