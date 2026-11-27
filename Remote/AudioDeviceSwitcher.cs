using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LuminaControl.Remote;

public sealed record AudioDeviceDto(string Id, string Name, bool IsDefault);

public static class AudioDeviceSwitcher
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid ClsidPolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid PkeyDeviceFriendlyNameFmtid = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private const uint PkeyDeviceFriendlyNamePid = 14;

    private const int DataFlowRender = 0;
    private const uint DeviceStateActive = 0x00000001;
    private const int RoleMultimedia = 1;
    private const int StgmRead = 0;
    private const ushort VtLpwstr = 31;

    public static (string DefaultId, string DefaultName, IReadOnlyList<AudioDeviceDto> Devices) GetOutputDevices()
    {
        var list = new List<AudioDeviceDto>();
        string defaultId = string.Empty;
        string defaultName = string.Empty;

        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
            if (type == null) return (defaultId, defaultName, list);
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator == null) return (defaultId, defaultName, list);

            if (enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out IMMDevice? defDev) == 0 && defDev != null)
            {
                try
                {
                    if (defDev.GetId(out string id) == 0 && !string.IsNullOrEmpty(id))
                        defaultId = id;
                    defaultName = ReadDeviceFriendlyName(defDev);
                }
                finally
                {
                    Marshal.ReleaseComObject(defDev);
                }
            }

            if (enumerator.EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out collection) == 0 && collection != null)
            {
                if (collection.GetCount(out uint count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out IMMDevice? dev) != 0 || dev == null)
                            continue;

                        try
                        {
                            if (dev.GetId(out string id) != 0 || string.IsNullOrEmpty(id))
                                continue;

                            string name = ReadDeviceFriendlyName(dev);
                            if (string.IsNullOrWhiteSpace(name))
                                name = "Аудиоустройство";

                            bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                            if (isDef && string.IsNullOrEmpty(defaultName))
                                defaultName = name;

                            list.Add(new AudioDeviceDto(id, name, isDef));
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(dev);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"AudioDeviceSwitcher: GetOutputDevices failed: {ex.Message}");
        }
        finally
        {
            if (collection != null) try { Marshal.ReleaseComObject(collection); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }

        return (defaultId, defaultName, list);
    }

    public static bool SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        object? policyObj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidPolicyConfigClient);
            if (type == null) return false;
            policyObj = Activator.CreateInstance(type);
            if (policyObj is not IPolicyConfig policy)
                return false;

            int hr0 = policy.SetDefaultEndpoint(deviceId, ERole.eConsole);
            int hr1 = policy.SetDefaultEndpoint(deviceId, ERole.eMultimedia);
            int hr2 = policy.SetDefaultEndpoint(deviceId, ERole.eCommunications);
            return hr0 == 0 || hr1 == 0 || hr2 == 0;
        }
        catch (Exception ex)
        {
            Logger.Log($"AudioDeviceSwitcher: SetDefaultOutputDevice failed: {ex.Message}");
            return false;
        }
        finally
        {
            if (policyObj != null) try { Marshal.ReleaseComObject(policyObj); } catch { }
        }
    }

    private static string ReadDeviceFriendlyName(IMMDevice dev)
    {
        IPropertyStore? store = null;
        var pv = new PROPVARIANT();
        try
        {
            if (dev.OpenPropertyStore(StgmRead, out store) != 0 || store == null)
                return string.Empty;

            var key = new PROPERTYKEY { fmtid = PkeyDeviceFriendlyNameFmtid, pid = PkeyDeviceFriendlyNamePid };
            if (store.GetValue(ref key, out pv) == 0 && pv.vt == VtLpwstr && pv.ptr != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(pv.ptr) ?? string.Empty;
            }
        }
        catch { }
        finally
        {
            try { PropVariantClear(ref pv); } catch { }
            if (store != null) try { Marshal.ReleaseComObject(store); } catch { }
        }
        return string.Empty;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private enum ERole : uint
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr ptr;
        public IntPtr ptr2;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        [PreserveSig] int Commit();
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore? ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice? ppDevice);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection? ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr pMixFormat);
        [PreserveSig] int GetProcessingPeriod([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out long pftDefaultPeriod, out long pftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pftPeriod);
        [PreserveSig] int GetShareMode([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pDeviceShareMode);
        [PreserveSig] int SetShareMode([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pDeviceShareMode);
        [PreserveSig] int GetPropertyValue([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr pKey, out IntPtr pPv);
        [PreserveSig] int SetPropertyValue([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, IntPtr pKey, IntPtr pPv);
        [PreserveSig] int SetDefaultEndpoint([In, MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, [In, MarshalAs(UnmanagedType.U4)] ERole eRole);
        [PreserveSig] int SetEndpointVisibility([In, MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
    }
}
