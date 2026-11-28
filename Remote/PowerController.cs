using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LuminaControl.Remote;

public readonly record struct SleepTimerState(bool Active, string Action, int RemainingSeconds);

public sealed class PowerController : IDisposable
{
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);
    private const uint WmSysCommand = 0x0112;
    private static readonly IntPtr ScMonitorPower = new(0xF170);
    private static readonly IntPtr MonitorPowerOff = new(2);

    private readonly object _sync = new();
    private Timer? _timer;
    private DateTimeOffset _targetUtc;
    private string _timerAction = "sleep";
    private bool _timerActive;

    public event Action<SleepTimerState>? TimerChanged;
    public static event Action? DisplaysTurningOff;

    public static void TurnOffDisplays()
    {
        try
        {
            DisplaysTurningOff?.Invoke();
            PostMessage(HwndBroadcast, WmSysCommand, ScMonitorPower, MonitorPowerOff);
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerController: TurnOffDisplays failed: {ex.Message}");
        }
    }

    public static void SleepPc()
    {
        try
        {
            SetSuspendState(false, false, false);
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerController: SleepPc failed: {ex.Message}");
        }
    }

    public static void RestartPc()
    {
        RunShutdown("-r -t 0");
    }

    public static void ShutdownPc()
    {
        RunShutdown("-s -t 0");
    }

    public SleepTimerState StartTimer(int minutes, string action)
    {
        minutes = Math.Clamp(minutes, 1, 720);
        string normalizedAction = string.Equals(action, "shutdown", StringComparison.OrdinalIgnoreCase)
            ? "shutdown"
            : "sleep";

        SleepTimerState snapshot;
        lock (_sync)
        {
            _timer?.Dispose();
            _timerAction = normalizedAction;
            _targetUtc = DateTimeOffset.UtcNow.AddMinutes(minutes);
            _timerActive = true;
            _timer = new Timer(OnTimerTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            snapshot = GetStateUnsafe();
        }

        TimerChanged?.Invoke(snapshot);
        return snapshot;
    }

    public SleepTimerState CancelTimer()
    {
        SleepTimerState snapshot;
        lock (_sync)
        {
            _timer?.Dispose();
            _timer = null;
            _timerActive = false;
            snapshot = new SleepTimerState(false, _timerAction, 0);
        }

        TimerChanged?.Invoke(snapshot);
        return snapshot;
    }

    public SleepTimerState GetTimerState()
    {
        lock (_sync)
        {
            return GetStateUnsafe();
        }
    }

    private SleepTimerState GetStateUnsafe()
    {
        if (!_timerActive) return new SleepTimerState(false, _timerAction, 0);
        int remaining = Math.Max(0, (int)Math.Ceiling((_targetUtc - DateTimeOffset.UtcNow).TotalSeconds));
        return new SleepTimerState(true, _timerAction, remaining);
    }

    private void OnTimerTick(object? state)
    {
        SleepTimerState snapshot;
        bool triggerNow = false;
        string actionToRun = "sleep";

        lock (_sync)
        {
            if (!_timerActive) return;

            int remaining = (int)Math.Ceiling((_targetUtc - DateTimeOffset.UtcNow).TotalSeconds);
            if (remaining <= 0)
            {
                _timerActive = false;
                _timer?.Dispose();
                _timer = null;
                actionToRun = _timerAction;
                triggerNow = true;
                snapshot = new SleepTimerState(false, _timerAction, 0);
            }
            else
            {
                snapshot = new SleepTimerState(true, _timerAction, remaining);
            }
        }

        TimerChanged?.Invoke(snapshot);

        if (triggerNow)
        {
            if (actionToRun == "shutdown") ShutdownPc();
            else SleepPc();
        }
    }

    private static void RunShutdown(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            Logger.Log($"PowerController: shutdown.exe ({args}) failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _timer?.Dispose();
            _timer = null;
            _timerActive = false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
