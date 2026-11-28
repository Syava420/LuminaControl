using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LuminaControl.Remote.Rgb;

public sealed class HidDeviceInfo
{
    public string DevicePath { get; init; } = string.Empty;
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort VersionNumber { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public short FeatureReportLength { get; init; }
}

/// <summary>
/// Низкоуровневый USB HID-транспорт для контроллера подсветки Lenovo Legion (ITE 8258).
/// </summary>
public static class HidTransport
{
    public const ushort IteVendorId = 0x048D;
    public const ushort Legion7Gen6Pid = 0xC968;
    public const ushort Legion7SlimGen6Pid = 0xC967;
    public const ushort TargetUsagePage = 0xFF89;
    public const ushort TargetUsage = 0x0007;
    public const int ExpectedFeatureLength = 192;

    private const int DigcfPresent = 0x00000002;
    private const int DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        int memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    public static List<HidDeviceInfo> EnumerateControllerInterfaces()
    {
        var results = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr infoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось перечислить HID-устройства Windows.");
        }

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (int index = 0; SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index, ref ifaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, IntPtr.Zero, 0, out int requiredSize, IntPtr.Zero);
                if (requiredSize <= 0) continue;

                IntPtr detailBuffer = Marshal.AllocHGlobal(requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, detailBuffer, requiredSize, out requiredSize, IntPtr.Zero))
                        continue;

                    IntPtr pathPtr = new(detailBuffer.ToInt64() + 4);
                    string? devicePath = Marshal.PtrToStringUni(pathPtr);
                    if (string.IsNullOrEmpty(devicePath)) continue;

                    HidDeviceInfo? info = ProbeInterface(devicePath);
                    if (info != null)
                        results.Add(info);
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(infoSet);
        }

        return results;
    }

    private static HidDeviceInfo? ProbeInterface(string devicePath)
    {
        using SafeFileHandle handle = CreateFile(devicePath, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        var attrs = new HIDD_ATTRIBUTES
        {
            Size = Marshal.SizeOf<HIDD_ATTRIBUTES>()
        };
        if (!HidD_GetAttributes(handle, ref attrs))
            return null;

        if (attrs.VendorID != IteVendorId || (attrs.ProductID != Legion7Gen6Pid && attrs.ProductID != Legion7SlimGen6Pid))
            return null;

        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed))
            return null;

        try
        {
            int status = HidP_GetCaps(preparsed, out HIDP_CAPS caps);
            if (status < 0)
                return null;

            return new HidDeviceInfo
            {
                DevicePath = devicePath,
                VendorId = attrs.VendorID,
                ProductId = attrs.ProductID,
                VersionNumber = attrs.VersionNumber,
                UsagePage = caps.UsagePage,
                Usage = caps.Usage,
                FeatureReportLength = (short)caps.FeatureReportByteLength
            };
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    public static HidDeviceInfo? FindControlInterface()
    {
        try
        {
            List<HidDeviceInfo> interfaces = EnumerateControllerInterfaces();
            foreach (HidDeviceInfo item in interfaces)
            {
                if (item.UsagePage == TargetUsagePage &&
                    item.Usage == TargetUsage &&
                    item.FeatureReportLength == ExpectedFeatureLength)
                {
                    return item;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"HidTransport: FindControlInterface failed: {ex.Message}");
        }
        return null;
    }

    public static SafeFileHandle OpenReadWrite(string devicePath)
    {
        SafeFileHandle handle = CreateFile(
            devicePath,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(
                err,
                $"Не удалось открыть HID-контроллер подсветки (код Win32: {err}). Возможно, устройство занято другим приложением или требует прав.");
        }
        return handle;
    }

    public static void SetFeature(SafeFileHandle handle, byte[] report)
    {
        if (report == null || report.Length != ExpectedFeatureLength)
            throw new ArgumentException("Пакет должен быть длиной ровно 192 байта.");

        if (!HidD_SetFeature(handle, report, report.Length))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"Ошибка HidD_SetFeature (код Win32: {err}).");
        }
    }

    public static byte[] GetFeature(SafeFileHandle handle, byte reportId)
    {
        byte[] buffer = new byte[ExpectedFeatureLength];
        buffer[0] = reportId;
        if (!HidD_GetFeature(handle, buffer, buffer.Length))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"Ошибка HidD_GetFeature (код Win32: {err}).");
        }
        return buffer;
    }
}
