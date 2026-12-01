using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace LuminaControl;

public interface IMonitor
{
    string Id { get; }
    string Name { get; }
    string DeviceName { get; }
    bool IsInternal { get; }
    int GetBrightness();
    void SetBrightness(int brightness);
}

public class InternalMonitor(string id, string name, string deviceName = @"\\.\DISPLAY1") : IMonitor
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string DeviceName { get; } = deviceName;
    public bool IsInternal => true;

    public int GetBrightness()
    {
        Logger.Log("InternalMonitor: GetBrightness starting WMI query...");
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("WmiMonitorBrightness"));
            using var collection = searcher.Get();
            foreach (var o in collection)
            {
                if (o is not ManagementObject mObj) continue;
                
                var instanceName = mObj["InstanceName"]?.ToString();
                if (string.IsNullOrEmpty(Id) || instanceName == Id)
                {
                    int curBrightness = Convert.ToInt32(mObj["CurrentBrightness"]);
                    Logger.Log($"InternalMonitor: GetBrightness success, val = {curBrightness}");
                    return curBrightness;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"InternalMonitor: GetBrightness FAILED: {ex.Message}");
        }
        return 50; // Fallback
    }

    public void SetBrightness(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 100);
        Logger.Log($"InternalMonitor: SetBrightness to {brightness} starting WMI query...");
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("WmiMonitorBrightnessMethods"));
            using var collection = searcher.Get();
            foreach (var o in collection)
            {
                if (o is not ManagementObject mObj) continue;

                var instanceName = mObj["InstanceName"]?.ToString();
                if (string.IsNullOrEmpty(Id) || instanceName == Id)
                {
                    Logger.Log($"InternalMonitor: WmiSetBrightness WMI method invoking for value {brightness}...");
                    mObj.InvokeMethod("WmiSetBrightness", [uint.MaxValue, (byte)brightness]);
                    Logger.Log("InternalMonitor: WmiSetBrightness WMI method returned");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"InternalMonitor: SetBrightness FAILED: {ex.Message}");
        }
    }
}

public class ExternalMonitor(string id, string name, int index, string deviceName = @"\\.\DISPLAY2", int initialBrightness = 50, int subIndex = 0) : IMonitor
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string DeviceName { get; } = deviceName;
    public bool IsInternal => false;
    private readonly int _index = index;
    private readonly int _subIndex = subIndex;
    private int _lastKnownBrightness = Math.Clamp(initialBrightness, 0, 100);

    public int GetBrightness()
    {
        Logger.Log($"ExternalMonitor({Name}): GetBrightness start");
        int currentBrightness = _lastKnownBrightness;
        MonitorApiHelper.OperateOnPhysicalMonitor(DeviceName, _subIndex, _index, (hPhys) =>
        {
            Logger.Log($"ExternalMonitor({Name}): calling GetMonitorBrightness API...");
            if (MonitorApiHelper.GetMonitorBrightness(hPhys, out _, out var cur, out _))
            {
                currentBrightness = (int)cur;
                _lastKnownBrightness = currentBrightness;
                Logger.Log($"ExternalMonitor({Name}): GetMonitorBrightness API success, val = {cur}");
            }
            else
            {
                Thread.Sleep(40);
                if (MonitorApiHelper.GetMonitorBrightness(hPhys, out _, out var retryCur, out _))
                {
                    currentBrightness = (int)retryCur;
                    _lastKnownBrightness = currentBrightness;
                    Logger.Log($"ExternalMonitor({Name}): GetMonitorBrightness API retry success, val = {retryCur}");
                }
                else
                {
                    Logger.Log($"ExternalMonitor({Name}): GetMonitorBrightness API FAILED (err=0x{Marshal.GetLastWin32Error():X8})");
                }
            }
        });
        return currentBrightness;
    }

    public void SetBrightness(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 100);
        _lastKnownBrightness = brightness;
        Logger.Log($"ExternalMonitor({Name}): SetBrightness to {brightness} start");
        MonitorApiHelper.OperateOnPhysicalMonitor(DeviceName, _subIndex, _index, (hPhys) =>
        {
            Logger.Log($"ExternalMonitor({Name}): calling SetMonitorBrightness API for value {brightness}...");
            bool success = MonitorApiHelper.SetMonitorBrightness(hPhys, (uint)brightness);
            if (!success)
            {
                Thread.Sleep(40);
                success = MonitorApiHelper.SetMonitorBrightness(hPhys, (uint)brightness);
            }
            Logger.Log($"ExternalMonitor({Name}): SetMonitorBrightness API returned, success = {success}");
        });
    }
}

internal static class MonitorApiHelper
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE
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

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("dxva2.dll", EntryPoint = "GetNumberOfPhysicalMonitorsFromHMONITOR", SetLastError = true)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", EntryPoint = "GetPhysicalMonitorsFromHMONITOR", SetLastError = true)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", EntryPoint = "DestroyPhysicalMonitors", SetLastError = true)]
    public static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", EntryPoint = "GetMonitorBrightness", SetLastError = true)]
    public static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", EntryPoint = "SetMonitorBrightness", SetLastError = true)]
    public static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    public delegate void PhysicalMonitorAction(IntPtr hPhysicalMonitor);

    public static void OperateOnPhysicalMonitor(string? deviceName, int targetSubIndex, int targetIndex, PhysicalMonitorAction action)
    {
        if (!string.IsNullOrEmpty(deviceName) &&
            OperateOnMatchingPhysicalMonitor((dev, sub, _) => sub == targetSubIndex && string.Equals(dev, deviceName, StringComparison.OrdinalIgnoreCase), action))
        {
            return;
        }

        OperateOnMatchingPhysicalMonitor((_, _, globalIdx) => globalIdx == targetIndex, action);
    }

    private static bool OperateOnMatchingPhysicalMonitor(Func<string, int, int, bool> isMatch, PhysicalMonitorAction action)
    {
        int currentIndex = 0;
        bool found = false;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData)
        {
            if (found) return true;

            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            string gdiDevice = GetMonitorInfo(hMonitor, ref mi) ? mi.szDevice : string.Empty;

            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var numPhysicalMonitors) && numPhysicalMonitors > 0)
            {
                var physicalMonitors = new PHYSICAL_MONITOR[numPhysicalMonitors];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, numPhysicalMonitors, physicalMonitors))
                {
                    for (int i = 0; i < numPhysicalMonitors; i++)
                    {
                        if (!found && isMatch(gdiDevice, i, currentIndex))
                        {
                            Logger.Log($"MonitorApiHelper: invoking action for physical monitor '{gdiDevice}' handle {physicalMonitors[i].hPhysicalMonitor}...");
                            action(physicalMonitors[i].hPhysicalMonitor);
                            Logger.Log("MonitorApiHelper: delegate action returned");
                            found = true;
                        }
                        currentIndex++;
                    }
                    DestroyPhysicalMonitors(numPhysicalMonitors, physicalMonitors);
                }
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }
}

public static class MonitorManager
{
    public static List<IMonitor> DiscoverMonitors()
    {
        var monitors = new List<IMonitor>();

        // 0. Map Windows GDI display names by PnP ID for accurate per-screen gamma control & EDID naming
        var pnpToDisplay = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var displayToPnp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var verifiedInternalDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string fallbackPrimaryDisplay = @"\\.\DISPLAY1";
        try
        {
            MonitorApiHelper.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMonitor, IntPtr hdcMonitor, ref MonitorApiHelper.RECT lprcMonitor, IntPtr dwData)
            {
                var mi = new MonitorApiHelper.MONITORINFOEX { cbSize = Marshal.SizeOf<MonitorApiHelper.MONITORINFOEX>() };
                if (MonitorApiHelper.GetMonitorInfo(hMonitor, ref mi) && !string.IsNullOrWhiteSpace(mi.szDevice))
                {
                    if ((mi.dwFlags & 1) != 0)
                        fallbackPrimaryDisplay = mi.szDevice;

                    var monDev = new MonitorApiHelper.DISPLAY_DEVICE { cb = Marshal.SizeOf<MonitorApiHelper.DISPLAY_DEVICE>() };
                    if (MonitorApiHelper.EnumDisplayDevices(mi.szDevice, 0, ref monDev, 0))
                    {
                        string? pnp = Remote.DisplayTopologyController.ExtractPnpSegment(monDev.DeviceID);
                        if (!string.IsNullOrEmpty(pnp))
                        {
                            pnpToDisplay[pnp] = mi.szDevice;
                            displayToPnp[mi.szDevice] = pnp;
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }

        var pnpToFriendlyName = ReadWmiMonitorNames();
        var displayToFriendlyName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in displayToPnp)
        {
            if (pnpToFriendlyName.TryGetValue(kv.Key, out string? friendly))
            {
                displayToFriendlyName[kv.Value] = friendly;
            }
        }

        // 1. Discover internal laptop monitors via WMI
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("WmiMonitorBrightness"));
            using var collection = searcher.Get();
            foreach (var o in collection)
            {
                if (o is not ManagementObject mObj) continue;
                
                var instanceName = mObj["InstanceName"]?.ToString() ?? string.Empty;
                var friendlyName = "Встроенный экран";
                string? pnp = Remote.DisplayTopologyController.ExtractPnpSegment(instanceName);
                string devName;
                if (!string.IsNullOrEmpty(pnp) && pnpToDisplay.TryGetValue(pnp, out var mapped))
                {
                    devName = mapped;
                    verifiedInternalDevices.Add(mapped);
                }
                else
                {
                    devName = fallbackPrimaryDisplay;
                }
                monitors.Add(new InternalMonitor(instanceName, friendlyName, devName));
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"WMI Monitor discovery FAILED: {ex.Message}");
        }

        // 2. Discover external monitors via DXVA2 Physical Monitor API (retry briefly if DDC/CI is still waking up)
        int[] retryDelaysMs = [450, 800];
        List<IMonitor> externalMonitors = [];
        for (int attempt = 0; attempt <= retryDelaysMs.Length; attempt++)
        {
            externalMonitors = ProbeExternalMonitors(verifiedInternalDevices, displayToFriendlyName, out bool pendingExternalProbe);
            if (!pendingExternalProbe || attempt == retryDelaysMs.Length)
                break;

            Logger.Log($"MonitorManager: external DDC/CI display not ready yet (attempt {attempt + 1}/{retryDelaysMs.Length + 1}), retrying in {retryDelaysMs[attempt]}ms...");
            Thread.Sleep(retryDelaysMs[attempt]);
        }

        monitors.AddRange(externalMonitors);
        Logger.Log($"MonitorManager: discovered {monitors.Count} monitor(s): {string.Join(", ", monitors.Select(m => $"{m.Name} [{m.DeviceName}]"))}");
        return monitors;
    }

    private static Dictionary<string, string> ReadWmiMonitorNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new SelectQuery("WmiMonitorID"));
            using var collection = searcher.Get();
            foreach (var o in collection)
            {
                if (o is not ManagementObject mObj) continue;
                string? pnp = Remote.DisplayTopologyController.ExtractPnpSegment(mObj["InstanceName"]?.ToString());
                if (string.IsNullOrEmpty(pnp)) continue;

                string friendly = DecodeWmiString(mObj["UserFriendlyName"]);
                if (!IsGenericMonitorDescription(friendly))
                {
                    names[pnp] = friendly;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"MonitorManager: WmiMonitorID query failed: {ex.Message}");
        }
        return names;
    }

    private static string DecodeWmiString(object? raw)
    {
        if (raw is not ushort[] codes || codes.Length == 0) return string.Empty;
        var chars = new char[codes.Length];
        int len = 0;
        foreach (ushort code in codes)
        {
            if (code == 0) break;
            chars[len++] = (char)code;
        }
        return len == 0 ? string.Empty : new string(chars, 0, len).Trim();
    }

    private static bool IsGenericMonitorDescription(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        string trimmed = name.Trim();
        return trimmed.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Generic Non-PnP Monitor", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Универсальный монитор PnP", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Универсальный монитор не PnP", StringComparison.OrdinalIgnoreCase);
    }

    private static List<IMonitor> ProbeExternalMonitors(
        HashSet<string> verifiedInternalDevices,
        Dictionary<string, string> displayToFriendlyName,
        out bool pendingExternalProbe)
    {
        var result = new List<IMonitor>();
        bool needsRetry = false;
        int fallbackCounter = 0;

        try
        {
            int index = 0;
            MonitorApiHelper.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMonitor, IntPtr hdcMonitor, ref MonitorApiHelper.RECT lprcMonitor, IntPtr dwData)
            {
                var mi = new MonitorApiHelper.MONITORINFOEX { cbSize = Marshal.SizeOf<MonitorApiHelper.MONITORINFOEX>() };
                string gdiDevice = MonitorApiHelper.GetMonitorInfo(hMonitor, ref mi) && !string.IsNullOrWhiteSpace(mi.szDevice)
                    ? mi.szDevice
                    : @"\\.\DISPLAY2";

                if (MonitorApiHelper.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var numPhysicalMonitors) && numPhysicalMonitors > 0)
                {
                    var physicalMonitors = new MonitorApiHelper.PHYSICAL_MONITOR[numPhysicalMonitors];
                    if (MonitorApiHelper.GetPhysicalMonitorsFromHMONITOR(hMonitor, numPhysicalMonitors, physicalMonitors))
                    {
                        for (int i = 0; i < numPhysicalMonitors; i++)
                        {
                            var rawDesc = physicalMonitors[i].szPhysicalMonitorDescription?.Trim();
                            string description;
                            if (!IsGenericMonitorDescription(rawDesc))
                            {
                                description = rawDesc!;
                            }
                            else if (displayToFriendlyName.TryGetValue(gdiDevice, out string? edidName) && !IsGenericMonitorDescription(edidName))
                            {
                                description = edidName;
                            }
                            else
                            {
                                fallbackCounter++;
                                description = fallbackCounter == 1 ? "Внешний монитор" : $"Внешний монитор {fallbackCounter}";
                            }

                            if (MonitorApiHelper.GetMonitorBrightness(physicalMonitors[i].hPhysicalMonitor, out _, out var cur, out _))
                            {
                                result.Add(new ExternalMonitor(
                                    $"External_{index}_{i}",
                                    description,
                                    index,
                                    gdiDevice,
                                    (int)cur,
                                    i
                                ));
                            }
                            else if (!verifiedInternalDevices.Contains(gdiDevice))
                            {
                                int err = Marshal.GetLastWin32Error();
                                Logger.Log($"MonitorManager: DDC/CI probe failed on '{gdiDevice}' ({description}), err=0x{err:X8}");
                                needsRetry = true;
                            }
                            index++;
                        }
                        MonitorApiHelper.DestroyPhysicalMonitors(numPhysicalMonitors, physicalMonitors);
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Logger.Log($"DDC/CI Monitor discovery FAILED: {ex.Message}");
        }

        pendingExternalProbe = needsRetry;
        return result;
    }
}
