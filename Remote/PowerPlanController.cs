using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LuminaControl.Remote;

public static partial class PowerPlanController
{
    private static readonly Guid SchemeBalanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid SchemePowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid SchemeHighPerf = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid SchemeUltimatePerf = new("c75992fc-4cf9-4267-91ba-328bb1b3598a");

    private static readonly Guid OverlayBestPowerEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid OverlayBalanced = Guid.Empty;
    private static readonly Guid OverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static string GetProfile()
    {
        if (TryGetLenovoSmartFanMode(out int fanMode))
        {
            return fanMode switch
            {
                1 => "quiet",
                3 => "turbo",
                _ => "balanced"
            };
        }

        Guid activeScheme = GetActiveSchemeGuid();
        if (activeScheme == SchemePowerSaver)
            return "quiet";

        if (activeScheme == SchemeUltimatePerf || activeScheme == SchemeHighPerf)
            return "turbo";

        if (PowerGetEffectiveOverlayScheme(out Guid overlay) == 0)
        {
            if (overlay == OverlayBestPowerEfficiency)
                return "quiet";
            if (overlay == OverlayBestPerformance)
                return "turbo";
        }

        return "balanced";
    }

    public static (bool Ok, string Profile) SetProfile(string profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            return (false, GetProfile());

        string normalized = profile.Trim().ToLowerInvariant();
        int? lenovoMode = normalized switch
        {
            "quiet" => 1,
            "balanced" => 2,
            "turbo" => 3,
            _ => null
        };
        if (lenovoMode.HasValue && TrySetLenovoSmartFanMode(lenovoMode.Value))
        {
            return (true, GetProfile());
        }

        HashSet<Guid> installedSchemes = ReadInstalledSchemes();
        bool ok;

        switch (normalized)
        {
            case "quiet":
                if (installedSchemes.Contains(SchemeBalanced))
                {
                    ok = SetActiveSchemeGuid(SchemeBalanced) &&
                         PowerSetActiveOverlayScheme(OverlayBestPowerEfficiency) == 0;
                    if (!ok && installedSchemes.Contains(SchemePowerSaver))
                        ok = SetActiveSchemeGuid(SchemePowerSaver);
                }
                else if (installedSchemes.Contains(SchemePowerSaver))
                {
                    ok = SetActiveSchemeGuid(SchemePowerSaver);
                }
                else
                {
                    ok = PowerSetActiveOverlayScheme(OverlayBestPowerEfficiency) == 0;
                }
                break;

            case "balanced":
                ok = (!installedSchemes.Contains(SchemeBalanced) || SetActiveSchemeGuid(SchemeBalanced)) &&
                     PowerSetActiveOverlayScheme(OverlayBalanced) == 0;
                break;

            case "turbo":
                if (installedSchemes.Contains(SchemeUltimatePerf))
                {
                    ok = SetActiveSchemeGuid(SchemeUltimatePerf);
                }
                else if (installedSchemes.Contains(SchemeHighPerf))
                {
                    ok = SetActiveSchemeGuid(SchemeHighPerf);
                }
                else
                {
                    ok = (!installedSchemes.Contains(SchemeBalanced) || SetActiveSchemeGuid(SchemeBalanced)) &&
                         PowerSetActiveOverlayScheme(OverlayBestPerformance) == 0;
                }
                break;

            default:
                return (false, GetProfile());
        }

        return (ok, GetProfile());
    }

    private static bool TryGetLenovoSmartFanMode(out int mode)
    {
        mode = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_GAMEZONE_DATA");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    using ManagementBaseObject? res = obj.InvokeMethod("GetSmartFanMode", null, null);
                    if (res?["Data"] != null)
                    {
                        mode = Convert.ToInt32(res["Data"]);
                        return mode is 1 or 2 or 3 or 255;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private static bool TrySetLenovoSmartFanMode(int mode)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_GAMEZONE_DATA");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    using ManagementBaseObject inParams = obj.GetMethodParameters("SetSmartFanMode");
                    inParams["Data"] = (uint)mode;
                    using ManagementBaseObject? res = obj.InvokeMethod("SetSmartFanMode", inParams, null);
                    if (res?["ReturnValue"] is bool ok) return ok;
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static Guid GetActiveSchemeGuid()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                return Marshal.PtrToStructure<Guid>(ptr);
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerPlanController: PowerGetActiveScheme failed: {ex.Message}");
        }
        finally
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
        }
        return SchemeBalanced;
    }

    private static bool SetActiveSchemeGuid(Guid schemeGuid)
    {
        try
        {
            Guid copy = schemeGuid;
            uint err = PowerSetActiveScheme(IntPtr.Zero, ref copy);
            if (err != 0)
            {
                Logger.Log($"PowerPlanController: PowerSetActiveScheme({schemeGuid}) failed err={err}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerPlanController: SetActiveSchemeGuid error: {ex.Message}");
            return false;
        }
    }

    private static HashSet<Guid> ReadInstalledSchemes()
    {
        var guids = new HashSet<Guid>();
        try
        {
            var psi = new ProcessStartInfo("powercfg.exe", "/L")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return guids;
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            foreach (Match m in GuidRegex().Matches(output))
            {
                if (Guid.TryParse(m.Value, out Guid g))
                    guids.Add(g);
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerPlanController: ReadInstalledSchemes error: {ex.Message}");
        }
        return guids;
    }

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid EffectiveOverlayPolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid OverlaySchemeGuid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
