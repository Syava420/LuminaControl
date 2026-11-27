using System;
using System.Runtime.InteropServices;

namespace LuminaControl.Remote;

public readonly record struct AudioState(int Volume, bool Muted, bool Available, string DeviceName = "");

public sealed class AudioController : IDisposable
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid AppEventContext = new("D3B8E2C1-4B3C-489F-9B6A-3E1F7C2A8B01");

    private const int DataFlowRender = 0;
    private const int RoleMultimedia = 1;
    private const int ClsCtxAll = 23;

    private readonly object _sync = new();
    private IMMDeviceEnumerator? _enumerator;
    private IAudioEndpointVolume? _endpointVolume;
    private VolumeNotificationSink? _notifySink;
    private string _deviceName = string.Empty;
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private int _lastWrittenVolume = -1;
    private bool _lastWrittenMute;
    private bool _disposed;

    public event Action<AudioState>? AudioChanged;

    public AudioController()
    {
        TryAttachEndpoint();
    }

    public AudioState RefreshAndGetState()
    {
        lock (_sync)
        {
            ReleaseEndpoint();
        }
        return GetState();
    }

    public AudioState GetState()
    {
        lock (_sync)
        {
            if (_disposed) return new AudioState(50, false, false, _deviceName);

            if (!EnsureEndpoint())
                return new AudioState(50, false, false, _deviceName);

            try
            {
                _endpointVolume!.GetMasterVolumeLevelScalar(out float scalar);
                _endpointVolume.GetMute(out bool muted);
                return new AudioState(Math.Clamp((int)Math.Round(scalar * 100f), 0, 100), muted, true, _deviceName);
            }
            catch (Exception ex)
            {
                Logger.Log($"AudioController: GetState failed: {ex.Message}");
                ReleaseEndpoint();
                return new AudioState(50, false, false, _deviceName);
            }
        }
    }

    public AudioState SetVolume(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        lock (_sync)
        {
            if (_disposed || !EnsureEndpoint())
                return new AudioState(percent, false, false, _deviceName);

            try
            {
                Guid ctx = AppEventContext;
                _endpointVolume!.SetMasterVolumeLevelScalar(percent / 100f, ref ctx);
                _endpointVolume.GetMute(out bool muted);
                _lastWriteUtc = DateTime.UtcNow;
                _lastWrittenVolume = percent;
                _lastWrittenMute = muted;
                return new AudioState(percent, muted, true, _deviceName);
            }
            catch (Exception ex)
            {
                Logger.Log($"AudioController: SetVolume failed: {ex.Message}");
                ReleaseEndpoint();
                return new AudioState(percent, false, false, _deviceName);
            }
        }
    }

    public AudioState SetMute(bool muted)
    {
        lock (_sync)
        {
            if (_disposed || !EnsureEndpoint())
                return new AudioState(50, muted, false, _deviceName);

            try
            {
                Guid ctx = AppEventContext;
                _endpointVolume!.SetMute(muted, ref ctx);
                _endpointVolume.GetMasterVolumeLevelScalar(out float scalar);
                int vol = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
                _lastWriteUtc = DateTime.UtcNow;
                _lastWrittenVolume = vol;
                _lastWrittenMute = muted;
                return new AudioState(vol, muted, true, _deviceName);
            }
            catch (Exception ex)
            {
                Logger.Log($"AudioController: SetMute failed: {ex.Message}");
                ReleaseEndpoint();
                return new AudioState(50, muted, false, _deviceName);
            }
        }
    }

    public AudioState ToggleMute()
    {
        var current = GetState();
        return SetMute(!current.Muted);
    }

    private bool EnsureEndpoint()
    {
        if (_endpointVolume != null)
            return true;
        return TryAttachEndpoint();
    }

    private bool TryAttachEndpoint()
    {
        try
        {
            if (_enumerator == null)
            {
                var type = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator);
                if (type == null) return false;
                _enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            }
            if (_enumerator == null) return false;

            int hr = _enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out IMMDevice? device);
            if (hr != 0 || device == null)
                return false;

            try
            {
                Guid iid = IidIAudioEndpointVolume;
                hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object? obj);
                if (hr != 0 || obj is not IAudioEndpointVolume endpoint)
                    return false;

                _endpointVolume = endpoint;
                _notifySink = new VolumeNotificationSink(OnEndpointVolumeNotify);
                _endpointVolume.RegisterControlChangeNotify(_notifySink);
                var (_, defName, _) = AudioDeviceSwitcher.GetOutputDevices();
                _deviceName = defName;
                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"AudioController: TryAttachEndpoint failed: {ex.Message}");
            ReleaseEndpoint();
            return false;
        }
    }

    private void OnEndpointVolumeNotify(AudioState state)
    {
        AudioState enriched;
        lock (_sync)
        {
            if ((DateTime.UtcNow - _lastWriteUtc).TotalMilliseconds < 300 &&
                state.Volume == _lastWrittenVolume &&
                state.Muted == _lastWrittenMute)
            {
                return;
            }
            enriched = state with { DeviceName = _deviceName };
        }
        AudioChanged?.Invoke(enriched);
    }

    private void ReleaseEndpoint()
    {
        if (_endpointVolume != null)
        {
            try
            {
                if (_notifySink != null)
                    _endpointVolume.UnregisterControlChangeNotify(_notifySink);
            }
            catch { }

            try
            {
                Marshal.ReleaseComObject(_endpointVolume);
            }
            catch { }

            _endpointVolume = null;
            _notifySink = null;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseEndpoint();
            if (_enumerator != null)
            {
                try { Marshal.ReleaseComObject(_enumerator); } catch { }
                _enumerator = null;
            }
        }
    }

    [ComImport]
    [Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig]
        int OnNotify(IntPtr pNotifyData);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        [PreserveSig] int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
        [PreserveSig] int VolumeStepUp(ref Guid pguidEventContext);
        [PreserveSig] int VolumeStepDown(ref Guid pguidEventContext);
        [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float pflMindB, out float pflMaxdB, out float pflIncrementdB);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioVolumeNotificationData
    {
        public Guid GuidEventContext;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Muted;
        public float MasterVolume;
        public uint Channels;
    }

    private sealed class VolumeNotificationSink(Action<AudioState> callback) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr pNotifyData)
        {
            if (pNotifyData == IntPtr.Zero) return 0;
            try
            {
                var data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotifyData);
                if (data.GuidEventContext == AppEventContext)
                    return 0;

                int vol = Math.Clamp((int)Math.Round(data.MasterVolume * 100f), 0, 100);
                callback(new AudioState(vol, data.Muted, true));
            }
            catch { }
            return 0;
        }
    }
}
