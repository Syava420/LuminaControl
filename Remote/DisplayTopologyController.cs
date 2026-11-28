using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public readonly record struct DisplayModeState(string Mode, int ScreenCount, bool CanSwitch);

public static class DisplayTopologyController
{
    private const uint EddAttachedToDesktop = 0x00000001;

    public static DisplayModeState GetDisplayModeState()
    {
        var active = System.Windows.Forms.Screen.AllScreens;
        int screenCount = active.Length;
        bool hasMultipleTargets = HasMultipleKnownDisplays(screenCount);

        if (screenCount >= 2)
        {
            return new DisplayModeState("extend", screenCount, true);
        }

        string singleMode = IsOnlyExternalDisplayActive() ? "external" : "internal";
        return new DisplayModeState(singleMode, screenCount, hasMultipleTargets);
    }

    public static bool SwitchMode(string mode, Action? onSettled = null)
    {
        string normalized = mode.ToLowerInvariant();
        string? arg = normalized switch
        {
            "internal" => "/internal",
            "extend" => "/extend",
            "external" => "/external",
            _ => null
        };
        if (arg == null) return false;

        try
        {
            // Already in requested topology: skip DisplaySwitch.exe so screens don't flicker, just resync monitors
            if (string.Equals(GetDisplayModeState().Mode, normalized, StringComparison.Ordinal))
            {
                if (onSettled != null)
                {
                    _ = Task.Run(onSettled);
                }
                return true;
            }

            Process.Start(new ProcessStartInfo("DisplaySwitch.exe", arg)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            if (onSettled != null)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1600).ConfigureAwait(false);
                    onSettled();
                });
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"DisplayTopologyController: DisplaySwitch {arg} failed: {ex.Message}");
            return false;
        }
    }

    internal static bool IsInternalDisplayDevice(string gdiDevice)
    {
        if (string.IsNullOrWhiteSpace(gdiDevice)) return false;
        HashSet<string> internalPnpIds = ReadInternalPnpIds();
        if (internalPnpIds.Count == 0) return false;

        var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        if (EnumDisplayDevices(gdiDevice, 0, ref mon, 0) &&
            (mon.StateFlags & EddAttachedToDesktop) != 0)
        {
            string? pnp = ExtractPnpSegment(mon.DeviceID);
            if (!string.IsNullOrEmpty(pnp) && internalPnpIds.Contains(pnp))
                return true;
        }
        return false;
    }

    private static bool IsOnlyExternalDisplayActive()
    {
        HashSet<string> internalPnpIds = ReadInternalPnpIds();
        if (internalPnpIds.Count == 0) return false;

        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var mon = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(screen.DeviceName, 0, ref mon, 0) &&
                (mon.StateFlags & EddAttachedToDesktop) != 0)
            {
                string? pnp = ExtractPnpSegment(mon.DeviceID);
                if (!string.IsNullOrEmpty(pnp) && internalPnpIds.Contains(pnp))
                    return false;
            }
        }
        return System.Windows.Forms.Screen.AllScreens.Length == 1;
    }

    private static bool HasMultipleKnownDisplays(int currentActiveCount)
    {
        if (currentActiveCount >= 2) return true;
        try
        {
            if (GetDisplayConfigBufferSizes(QdcAllPaths, out uint numPathArrayElements, out _) == 0)
            {
                return numPathArrayElements > 1;
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"DisplayTopologyController: GetDisplayConfigBufferSizes failed: {ex.Message}");
        }
        return true;
    }

    private static HashSet<string> ReadInternalPnpIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("WmiMonitorBrightness"));
            using var collection = searcher.Get();
            foreach (var o in collection)
            {
                if (o is not ManagementObject mObj) continue;
                string? pnp = ExtractPnpSegment(mObj["InstanceName"]?.ToString());
                if (!string.IsNullOrEmpty(pnp))
                    ids.Add(pnp);
            }
        }
        catch { }
        return ids;
    }

    internal static string? ExtractPnpSegment(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        string[] parts = deviceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : null;
    }

    private const uint QdcAllPaths = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);
}
