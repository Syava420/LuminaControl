using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace LuminaControl.Remote.Rgb;

public enum LightingZone
{
    Keyboard = 0xA1,
    Logo = 0xA2,
    Vents = 0xA3,
    NeonStrip = 0xA4
}

public readonly struct RgbColor
{
    public byte R { get; }
    public byte G { get; }
    public byte B { get; }

    public RgbColor(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? input, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        string cleaned = input.Trim().TrimStart('#');
        if (cleaned.Length != 6)
            return false;

        if (!byte.TryParse(cleaned.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
            !byte.TryParse(cleaned.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
            !byte.TryParse(cleaned.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return false;
        }

        color = new RgbColor(r, g, b);
        return true;
    }
}

/// <summary>
/// Формирование HID-пакетов управления зональной и поклавишной RGB-подсветкой Lenovo Legion 7.
/// </summary>
public static class LegionProtocol
{
    private const byte ReportId = 0x07;
    private const byte OpHardwareMode = 0xB1;
    private const byte OpSoftwareMode = 0xB2;
    private const int MaxLedsPerPacket = 47;

    private static readonly byte[] KeyboardLedIds =
    [
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b, 0x0c,
        0x0d, 0x0e, 0x0f, 0x10, 0x11, 0x12, 0x13, 0x14, 0x16, 0x17, 0x18, 0x19,
        0x1a, 0x1b, 0x1c, 0x1d, 0x1e, 0x1f, 0x20, 0x21, 0x22, 0x23, 0x25, 0x26,
        0x27, 0x28, 0x29, 0x2b, 0x2c, 0x2d, 0x2e, 0x2f, 0x30, 0x31, 0x32, 0x33,
        0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x3b, 0x40, 0x42, 0x43, 0x44,
        0x45, 0x46, 0x47, 0x48, 0x49, 0x4a, 0x4b, 0x4c, 0x4d, 0x4e, 0x4f, 0x50,
        0x51, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x5b, 0x5c, 0x5d, 0x5e, 0x5f,
        0x60, 0x61, 0x62, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x6a, 0x6b, 0x6c,
        0x6d, 0x6e, 0x6f, 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78,
        0x79, 0x7a, 0x7b, 0x7c, 0x7d, 0x7f, 0x80, 0x81, 0x82, 0x83, 0x85, 0x86,
        0x87, 0x88, 0x89, 0x8a, 0x8b, 0x8c, 0x8d, 0x8e, 0x8f, 0x90, 0x91, 0x92,
        0x93, 0x96, 0x97, 0x98, 0x99, 0x9a, 0x9b, 0x9c, 0x9d, 0x9e, 0x9f, 0xa0,
        0xa1, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7, 0xa8
    ];

    private static readonly byte[] LogoLedIds = BuildRange(1, 13);
    private static readonly byte[] VentsLedIds = BuildRange(1, 106);
    private static readonly byte[] NeonLedIds = BuildRange(1, 99);

    private static byte[] BuildRange(int startInclusive, int endInclusive)
    {
        byte[] arr = new byte[endInclusive - startInclusive + 1];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = (byte)(startInclusive + i);
        return arr;
    }

    public static byte[] GetZoneLedIds(LightingZone zone) => zone switch
    {
        LightingZone.Keyboard => KeyboardLedIds,
        LightingZone.Logo => LogoLedIds,
        LightingZone.Vents => VentsLedIds,
        LightingZone.NeonStrip => NeonLedIds,
        _ => throw new ArgumentOutOfRangeException(nameof(zone))
    };

    public static RgbColor ScaleBrightness(RgbColor color, int brightnessPercent)
    {
        int clamped = Math.Clamp(brightnessPercent, 0, 100);
        double factor = clamped / 100.0;
        byte r = (byte)Math.Clamp((int)Math.Round(color.R * factor), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(color.G * factor), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(color.B * factor), 0, 255);
        return new RgbColor(r, g, b);
    }

    public static byte[] BuildCommandPacket(byte opCode)
    {
        byte[] pkt = new byte[HidTransport.ExpectedFeatureLength];
        pkt[0] = ReportId;
        pkt[1] = opCode;
        return pkt;
    }

    public static List<byte[]> BuildZonePackets(
        LightingZone zone,
        RgbColor baseColor,
        IDictionary<byte, RgbColor>? ledOverrides,
        int brightnessPercent)
    {
        byte[] ids = GetZoneLedIds(zone);
        var packets = new List<byte[]>();

        for (int offset = 0; offset < ids.Length; offset += MaxLedsPerPacket)
        {
            int count = Math.Min(MaxLedsPerPacket, ids.Length - offset);
            byte[] pkt = new byte[HidTransport.ExpectedFeatureLength];
            pkt[0] = ReportId;
            pkt[1] = (byte)zone;
            pkt[2] = (byte)count;
            pkt[3] = 0x00;

            for (int i = 0; i < count; i++)
            {
                byte ledId = ids[offset + i];
                RgbColor rawColor = baseColor;
                if (ledOverrides != null && ledOverrides.TryGetValue(ledId, out RgbColor overrideColor))
                    rawColor = overrideColor;

                RgbColor scaled = ScaleBrightness(rawColor, brightnessPercent);
                int pos = 4 + i * 4;
                pkt[pos] = ledId;
                pkt[pos + 1] = scaled.R;
                pkt[pos + 2] = scaled.G;
                pkt[pos + 3] = scaled.B;
            }

            packets.Add(pkt);
        }

        return packets;
    }

    public static HidDeviceInfo RequireController()
    {
        HidDeviceInfo? info = HidTransport.FindControlInterface();
        return info ?? throw new InvalidOperationException(
            "Контроллер подсветки Lenovo Legion (VID_048D / PID_C968, UsagePage FF89, Usage 0007) не найден.");
    }

    public static byte[] ReadInformation(byte infoId)
    {
        HidDeviceInfo info = RequireController();
        using SafeFileHandle handle = HidTransport.OpenReadWrite(info.DevicePath);
        HidTransport.SetFeature(handle, BuildCommandPacket(infoId));
        return HidTransport.GetFeature(handle, ReportId);
    }

    public static string DetectKeyboardLayout()
    {
        try
        {
            byte[] resp = ReadInformation(0x07);
            if (resp.Length > 4)
            {
                byte code = resp[4];
                return code is >= 16 and <= 40 ? "ISO" : "ANSI";
            }
        }
        catch
        {
            // Fall back to ISO when firmware query is temporarily unavailable.
        }
        return "ISO";
    }

    public static void ApplyFullState(
        IDictionary<LightingZone, RgbColor> zoneColors,
        IDictionary<byte, RgbColor>? keyboardKeyOverrides,
        IDictionary<LightingZone, int>? zoneBrightness,
        int fallbackBrightness)
    {
        HidDeviceInfo info = RequireController();
        using SafeFileHandle handle = HidTransport.OpenReadWrite(info.DevicePath);
        HidTransport.SetFeature(handle, BuildCommandPacket(OpSoftwareMode));

        foreach (KeyValuePair<LightingZone, RgbColor> kvp in zoneColors)
        {
            IDictionary<byte, RgbColor>? overrides = kvp.Key == LightingZone.Keyboard
                ? keyboardKeyOverrides
                : null;
            int bright = fallbackBrightness;
            if (zoneBrightness != null && zoneBrightness.TryGetValue(kvp.Key, out int zBright))
                bright = zBright;

            foreach (byte[] pkt in BuildZonePackets(kvp.Key, kvp.Value, overrides, bright))
            {
                HidTransport.SetFeature(handle, pkt);
            }
        }
    }

    public static void TurnOffAll()
    {
        var black = new RgbColor(0, 0, 0);
        var map = new Dictionary<LightingZone, RgbColor>
        {
            [LightingZone.Keyboard] = black,
            [LightingZone.Logo] = black,
            [LightingZone.Vents] = black,
            [LightingZone.NeonStrip] = black
        };
        ApplyFullState(map, null, null, 0);
    }

    public static void RestoreHardwareMode()
    {
        HidDeviceInfo info = RequireController();
        using SafeFileHandle handle = HidTransport.OpenReadWrite(info.DevicePath);
        HidTransport.SetFeature(handle, BuildCommandPacket(OpHardwareMode));
    }
}
