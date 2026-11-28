using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LuminaControl.Remote;

public readonly record struct NightModeState(bool Enabled, int Warmth);

public sealed class DisplayGammaController : IDisposable
{
    private const double MinSafeChannelFloor = 0.506;
    private readonly object _sync = new();
    private readonly Dictionary<string, int> _softwareDim = new(StringComparer.OrdinalIgnoreCase);

    private bool _nightEnabled;
    private int _nightWarmth = 55;
    private bool _disposed;

    public NightModeState GetNightModeState()
    {
        lock (_sync)
        {
            return new NightModeState(_nightEnabled, _nightWarmth);
        }
    }

    public int GetMonitorSoftwareDim(string? deviceName)
    {
        string key = NormalizeDeviceKey(deviceName);
        lock (_sync)
        {
            if (_softwareDim.TryGetValue(key, out int dim))
                return dim;
            return _softwareDim.TryGetValue("*", out int wild) ? wild : 0;
        }
    }

    public void SetMonitorSoftwareDim(string? deviceName, int dimPercent)
    {
        int clamped = Math.Clamp(dimPercent, 0, 60);
        string targetKey = NormalizeDeviceKey(deviceName);

        bool nightEnabled;
        int nightWarmth;
        lock (_sync)
        {
            if (_disposed) return;
            if (clamped == 0)
                _softwareDim.Remove(targetKey);
            else
                _softwareDim[targetKey] = clamped;

            nightEnabled = _nightEnabled;
            nightWarmth = _nightWarmth;
        }

        if (targetKey == "*")
        {
            ReapplyAll();
        }
        else
        {
            ApplyToDevice(targetKey, clamped, nightEnabled, nightWarmth);
        }
    }

    public NightModeState SetNightMode(bool enabled, int warmth)
    {
        int clampedWarmth = Math.Clamp(warmth, 15, 100);
        NightModeState state;
        lock (_sync)
        {
            if (_disposed) return new NightModeState(false, _nightWarmth);
            _nightEnabled = enabled;
            _nightWarmth = clampedWarmth;
            state = new NightModeState(_nightEnabled, _nightWarmth);
        }

        ReapplyAll();
        return state;
    }

    public void ReapplyAll()
    {
        Dictionary<string, int> dimsSnapshot;
        bool nightEnabled;
        int nightWarmth;

        lock (_sync)
        {
            if (_disposed) return;
            dimsSnapshot = new Dictionary<string, int>(_softwareDim, StringComparer.OrdinalIgnoreCase);
            nightEnabled = _nightEnabled;
            nightWarmth = _nightWarmth;
        }

        foreach (string dev in GetActiveDisplayDevices())
        {
            int dim = 0;
            if (dimsSnapshot.TryGetValue(dev, out int exact))
                dim = exact;
            else if (dimsSnapshot.TryGetValue("*", out int wild))
                dim = wild;

            ApplyToDevice(dev, dim, nightEnabled, nightWarmth);
        }
    }

    public void ResetAll()
    {
        lock (_sync)
        {
            _softwareDim.Clear();
            _nightEnabled = false;
        }

        foreach (string dev in GetActiveDisplayDevices())
        {
            ApplyNeutralRamp(dev);
        }
    }

    private static string NormalizeDeviceKey(string? deviceName) =>
        string.IsNullOrWhiteSpace(deviceName) ? "*" : deviceName.Trim();

    private static void ApplyToDevice(string deviceName, int dimPercent, bool nightEnabled, int warmth)
    {
        if (dimPercent <= 0 && !nightEnabled)
        {
            ApplyNeutralRamp(deviceName);
            return;
        }

        double dimFrac = Math.Clamp(dimPercent / 60.0, 0.0, 1.0);
        double warmFrac = nightEnabled ? Math.Clamp(warmth / 100.0, 0.0, 1.0) : 0.0;

        // Keep every RGB[255] >= 0.506 so Intel/NVIDIA GDI validation accepts the LUT reliably,
        // while raising perceptual gamma drops typical midtones deeply without flat black clipping.
        double topScale = 1.0 - 0.48 * dimFrac;
        double gamma = 1.0 + 1.45 * dimFrac;

        double rMul = 1.0;
        double gMul = 1.0 - 0.19 * warmFrac;
        double bMul = 1.0 - 0.46 * warmFrac;

        double rTop = Math.Clamp(topScale * rMul, MinSafeChannelFloor, 1.0);
        double gTop = Math.Clamp(topScale * gMul, MinSafeChannelFloor, 1.0);
        double bTop = Math.Clamp(topScale * bMul, MinSafeChannelFloor, 1.0);

        if (nightEnabled)
        {
            // Preserve subtle amber ratio when extra dim compresses blue toward the GDI floor.
            double minWarmGap = 1.0 + 0.35 * warmFrac;
            if (rTop / bTop < minWarmGap)
            {
                rTop = Math.Min(0.88, bTop * minWarmGap);
                gTop = Math.Min(0.80, bTop * (1.0 + 0.18 * warmFrac));
            }
        }

        if (!TrySetRamp(deviceName, BuildRamp(gamma, rTop, gTop, bTop)))
        {
            // Fallback slightly higher floor if a strict driver rejects 0.506.
            TrySetRamp(deviceName, BuildRamp(
                1.0 + 1.15 * dimFrac,
                Math.Max(0.58, rTop),
                Math.Max(0.56, gTop),
                Math.Max(0.54, bTop)));
        }
    }

    private static void ApplyNeutralRamp(string deviceName)
    {
        var ramp = new RAMP { R = new ushort[256], G = new ushort[256], B = new ushort[256] };
        for (int i = 0; i < 256; i++)
        {
            ushort val = (ushort)(i * 257);
            ramp.R[i] = val;
            ramp.G[i] = val;
            ramp.B[i] = val;
        }
        TrySetRamp(deviceName, ramp);
    }

    private static RAMP BuildRamp(double gamma, double rTop, double gTop, double bTop)
    {
        var ramp = new RAMP { R = new ushort[256], G = new ushort[256], B = new ushort[256] };
        for (int i = 0; i < 256; i++)
        {
            double curved = Math.Pow(i / 255.0, gamma);
            ramp.R[i] = (ushort)Math.Clamp((int)Math.Round(curved * rTop * 65535.0), 0, 65535);
            ramp.G[i] = (ushort)Math.Clamp((int)Math.Round(curved * gTop * 65535.0), 0, 65535);
            ramp.B[i] = (ushort)Math.Clamp((int)Math.Round(curved * bTop * 65535.0), 0, 65535);
        }
        return ramp;
    }

    private static bool TrySetRamp(string deviceName, RAMP ramp)
    {
        IntPtr hdc = CreateDC("DISPLAY", deviceName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;
        try
        {
            bool ok = SetDeviceGammaRamp(hdc, ref ramp);
            if (!ok)
            {
                Logger.Log($"DisplayGammaController: SetDeviceGammaRamp rejected for {deviceName}");
            }
            return ok;
        }
        catch (Exception ex)
        {
            Logger.Log($"DisplayGammaController: SetDeviceGammaRamp error for {deviceName}: {ex.Message}");
            return false;
        }
        finally
        {
            DeleteDC(hdc);
        }
    }

    private static List<string> GetActiveDisplayDevices()
    {
        var list = new List<string>();
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            if (!string.IsNullOrWhiteSpace(screen.DeviceName))
                list.Add(screen.DeviceName);
        }
        if (list.Count == 0)
            list.Add(@"\\.\DISPLAY1");
        return list;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        foreach (string dev in GetActiveDisplayDevices())
        {
            ApplyNeutralRamp(dev);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAMP
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] R;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] G;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ushort[] B;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDC(string lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool SetDeviceGammaRamp(IntPtr hdc, ref RAMP ramp);
}
