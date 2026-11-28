using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LuminaControl.Remote.Rgb;

/// <summary>
/// Невидимое окно Win32 на UI-потоке для отслеживания системного выключения/включения экранов (GUID_CONSOLE_DISPLAY_STATE).
/// </summary>
public sealed class MonitorPowerWatcher : NativeWindow, IDisposable
{
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtPowerSettingChange = 0x8013;
    private const int DeviceNotifyWindowHandle = 0x00000000;

    private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public int DataLength;
        public byte Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    private readonly Action<bool> _onDisplayPowerChanged;
    private IntPtr _notifyHandle;
    private bool _hasObservedState;
    private bool _lastDisplayOn = true;
    private bool _disposed;

    public MonitorPowerWatcher(Action<bool> onDisplayPowerChanged)
    {
        _onDisplayPowerChanged = onDisplayPowerChanged;
        var cp = new CreateParams
        {
            Caption = "LuminaControlMonitorPowerWatcher",
            Width = 0,
            Height = 0
        };
        CreateHandle(cp);

        Guid guid = GuidConsoleDisplayState;
        _notifyHandle = RegisterPowerSettingNotification(Handle, ref guid, DeviceNotifyWindowHandle);
        if (_notifyHandle == IntPtr.Zero)
        {
            Logger.Log($"MonitorPowerWatcher: RegisterPowerSettingNotification failed ({Marshal.GetLastWin32Error()})");
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmPowerBroadcast && m.WParam.ToInt32() == PbtPowerSettingChange && m.LParam != IntPtr.Zero)
        {
            var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(m.LParam);
            if (setting.PowerSetting == GuidConsoleDisplayState && setting.DataLength >= 1)
            {
                // 0 = Off, 1 = On, 2 = Dimmed
                bool displayOn = setting.Data != 0;
                bool isInitial = !_hasObservedState;
                bool changed = isInitial || _lastDisplayOn != displayOn;
                _hasObservedState = true;
                _lastDisplayOn = displayOn;

                // Ignore the initial synchronous "On" notification emitted right upon registration.
                if (changed && (!isInitial || !displayOn))
                {
                    Logger.Log($"MonitorPowerWatcher: console display state -> {(displayOn ? "ON" : "OFF")} (raw={setting.Data})");
                    _onDisplayPowerChanged(displayOn);
                }
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_notifyHandle != IntPtr.Zero)
        {
            try { UnregisterPowerSettingNotification(_notifyHandle); } catch { }
            _notifyHandle = IntPtr.Zero;
        }

        if (Handle != IntPtr.Zero)
        {
            try { DestroyHandle(); } catch { }
        }
    }
}
