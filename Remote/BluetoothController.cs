using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Radios;

namespace LuminaControl.Remote;

public sealed record BluetoothDeviceDto(string Address, string Name, bool Connected, bool IsAudio);

public sealed record BluetoothStateDto(bool Available, bool Enabled, IReadOnlyList<BluetoothDeviceDto> Devices);

public sealed record BluetoothActionResult(bool Ok, string Message, BluetoothStateDto State);

public static class BluetoothController
{
    private const uint ServiceDisable = 0x00;
    private const uint ServiceEnable = 0x01;

    private static readonly Guid GuidAudioSink = new("0000110B-0000-1000-8000-00805F9B34FB");
    private static readonly Guid GuidHandsFree = new("0000111E-0000-1000-8000-00805F9B34FB");
    private static readonly Guid GuidHeadset = new("00001108-0000-1000-8000-00805F9B34FB");

    private static readonly Guid[] AudioProfileGuids = [GuidAudioSink, GuidHandsFree, GuidHeadset];

    public static async Task<BluetoothStateDto> GetStateAsync()
    {
        var (available, enabled) = await GetRadioStatusAsync().ConfigureAwait(false);
        var devices = EnumeratePairedDevices();
        if (devices.Count > 0 && !available)
            available = true;

        return new BluetoothStateDto(available, enabled, devices);
    }

    public static async Task<BluetoothActionResult> SetRadioEnabledAsync(bool enable)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
            {
                return new BluetoothActionResult(false, "Нет доступа к управлению Bluetooth-радио.", await GetStateAsync().ConfigureAwait(false));
            }

            var radios = await Radio.GetRadiosAsync();
            Radio? btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (btRadio == null)
            {
                return new BluetoothActionResult(false, "Bluetooth-адаптер не найден.", await GetStateAsync().ConfigureAwait(false));
            }

            var result = await btRadio.SetStateAsync(enable ? RadioState.On : RadioState.Off);
            if (result != RadioAccessStatus.Allowed)
            {
                return new BluetoothActionResult(false, $"Не удалось переключить Bluetooth ({result}).", await GetStateAsync().ConfigureAwait(false));
            }

            await Task.Delay(500).ConfigureAwait(false);
            var state = await GetStateAsync().ConfigureAwait(false);
            return new BluetoothActionResult(true, enable ? "Bluetooth включён" : "Bluetooth выключен", state);
        }
        catch (Exception ex)
        {
            Logger.Log($"BluetoothController: SetRadioEnabledAsync failed: {ex.Message}");
            return new BluetoothActionResult(false, $"Ошибка переключения Bluetooth: {ex.Message}", await GetStateAsync().ConfigureAwait(false));
        }
    }

    public static async Task<BluetoothActionResult> SetDeviceConnectedAsync(string addressHex, bool connect)
    {
        if (string.IsNullOrWhiteSpace(addressHex) ||
            !ulong.TryParse(addressHex.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong targetAddress))
        {
            return new BluetoothActionResult(false, "Некорректный адрес устройства.", await GetStateAsync().ConfigureAwait(false));
        }

        return await Task.Run(async () =>
        {
            var rp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr hFindRadio = BluetoothFindFirstRadio(ref rp, out IntPtr hRadio);
            if (hFindRadio != IntPtr.Zero) BluetoothFindRadioClose(hFindRadio);

            if (hRadio == IntPtr.Zero)
            {
                return new BluetoothActionResult(false, "Bluetooth выключен или адаптер не найден.", await GetStateAsync().ConfigureAwait(false));
            }

            try
            {
                if (!TryFindDeviceByAddress(targetAddress, out BLUETOOTH_DEVICE_INFO devInfo))
                {
                    return new BluetoothActionResult(false, "Устройство не найдено в списке сопряжённых.", await GetStateAsync().ConfigureAwait(false));
                }

                uint svcCount = 32;
                var installed = new Guid[svcCount];
                uint enumErr = BluetoothEnumerateInstalledServices(hRadio, ref devInfo, ref svcCount, installed);
                var installedList = enumErr == 0
                    ? installed.Take((int)Math.Min(svcCount, (uint)installed.Length)).ToList()
                    : new List<Guid>();

                var targets = AudioProfileGuids.Where(g => installedList.Contains(g)).ToList();
                if (targets.Count == 0)
                {
                    targets.Add(GuidAudioSink);
                }

                uint flag = connect ? ServiceEnable : ServiceDisable;
                uint lastErr = 0;
                bool anySucceeded = false;

                foreach (Guid svc in targets)
                {
                    Guid svcCopy = svc;
                    uint err = BluetoothSetServiceState(hRadio, ref devInfo, ref svcCopy, flag);
                    if (err == 0)
                    {
                        anySucceeded = true;
                    }
                    else
                    {
                        lastErr = err;
                        Logger.Log($"BluetoothController: SetServiceState({devInfo.szName}, {svc}, {flag}) err={err}");
                    }
                }

                await Task.Delay(connect ? 900 : 450).ConfigureAwait(false);
                var state = await GetStateAsync().ConfigureAwait(false);

                if (anySucceeded)
                {
                    return new BluetoothActionResult(true, connect ? $"Подключено: {devInfo.szName}" : $"Отключено: {devInfo.szName}", state);
                }

                string msg = lastErr switch
                {
                    5 => "Для переключения этого BT-устройства нужен запуск LuminaControl от имени администратора.",
                    1167 or 1168 => $"{devInfo.szName} не отвечает — включи устройство или достань наушники из кейса.",
                    _ => $"Не удалось {(connect ? "подключить" : "отключить")} {devInfo.szName} (код {lastErr})."
                };

                return new BluetoothActionResult(false, msg, state);
            }
            catch (Exception ex)
            {
                Logger.Log($"BluetoothController: SetDeviceConnectedAsync failed: {ex.Message}");
                return new BluetoothActionResult(false, $"Ошибка Bluetooth: {ex.Message}", await GetStateAsync().ConfigureAwait(false));
            }
            finally
            {
                CloseHandle(hRadio);
            }
        }).ConfigureAwait(false);
    }

    private static async Task<(bool Available, bool Enabled)> GetRadioStatusAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            Radio? btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (btRadio != null)
            {
                return (true, btRadio.State == RadioState.On);
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"BluetoothController: GetRadioStatusAsync failed: {ex.Message}");
        }

        var rp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
        IntPtr hFind = BluetoothFindFirstRadio(ref rp, out IntPtr hRadio);
        bool exists = hFind != IntPtr.Zero;
        if (hFind != IntPtr.Zero) BluetoothFindRadioClose(hFind);
        if (hRadio != IntPtr.Zero) CloseHandle(hRadio);
        return (exists, exists);
    }

    private static List<BluetoothDeviceDto> EnumeratePairedDevices()
    {
        var list = new List<BluetoothDeviceDto>();
        try
        {
            var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnConnected = true
            };
            var di = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>()
            };

            IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref di);
            if (hFind == IntPtr.Zero) return list;

            try
            {
                do
                {
                    if (string.IsNullOrWhiteSpace(di.szName))
                        continue;

                    bool isAudio = (di.ulClassofDevice & 0x1F00) == 0x0400;
                    list.Add(new BluetoothDeviceDto(
                        di.Address.ToString("X12", CultureInfo.InvariantCulture),
                        di.szName,
                        di.fConnected,
                        isAudio
                    ));
                }
                while (BluetoothFindNextDevice(hFind, ref di));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"BluetoothController: EnumeratePairedDevices failed: {ex.Message}");
        }

        return list
            .OrderByDescending(d => d.Connected)
            .ThenByDescending(d => d.IsAudio)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool TryFindDeviceByAddress(ulong targetAddress, out BLUETOOTH_DEVICE_INFO matched)
    {
        var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = true,
            fReturnRemembered = true,
            fReturnConnected = true
        };
        var di = new BLUETOOTH_DEVICE_INFO
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>()
        };

        IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref di);
        if (hFind != IntPtr.Zero)
        {
            try
            {
                do
                {
                    if (di.Address == targetAddress)
                    {
                        matched = di;
                        return true;
                    }
                }
                while (BluetoothFindNextDevice(hFind, ref di));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }
        }

        matched = default;
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS
    {
        public uint dwSize;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern uint BluetoothEnumerateInstalledServices(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref uint pcServices, [Out] Guid[] pGuidServices);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref Guid pGuidService, uint dwServiceFlags);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);
}
