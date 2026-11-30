using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace LuminaControl.Remote;

/// <summary>
/// Lightweight STA monitor that detects when PC input focus enters or leaves an editable text field
/// (using Win32 caret info + Windows UI Automation), only active while remote clients are connected.
/// </summary>
public sealed class TextFocusMonitor : IDisposable
{
    private readonly Func<bool> _hasActiveClients;
    private readonly Action<bool, bool> _onFocusChanged;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;

    private volatile bool _disposed;
    private volatile bool _lastFocused;
    private long _lastClickPulseMs;

    public TextFocusMonitor(Func<bool> hasActiveClients, Action<bool, bool> onFocusChanged)
    {
        _hasActiveClients = hasActiveClients;
        _onFocusChanged = onFocusChanged;
        _thread = new Thread(MonitorLoop)
        {
            IsBackground = true,
            Name = "LuminaTextFocusMonitor"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void NotifyRemoteClick()
    {
        if (_disposed) return;
        Volatile.Write(ref _lastClickPulseMs, Environment.TickCount64);
        try { _wake.Set(); } catch { }
    }

    private void MonitorLoop()
    {
        while (!_disposed)
        {
            if (!_hasActiveClients())
            {
                _lastFocused = false;
                _wake.WaitOne(500);
                continue;
            }

            long sinceClick = Environment.TickCount64 - Volatile.Read(ref _lastClickPulseMs);
            if (sinceClick is >= 0 and < 90)
            {
                _wake.WaitOne(75);
                if (_disposed) break;
            }

            bool current = IsEditableElementFocused();
            if (current != _lastFocused)
            {
                _lastFocused = current;
                bool recentClick = (Environment.TickCount64 - Volatile.Read(ref _lastClickPulseMs)) < 1200;
                try { _onFocusChanged(current, recentClick); } catch { }
            }

            _wake.WaitOne(200);
        }
    }

    private static bool IsEditableElementFocused()
    {
        try
        {
            var gui = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
            if (GetGUIThreadInfo(0, ref gui) && ((gui.flags & 0x00000001) != 0 || gui.hwndCaret != IntPtr.Zero))
            {
                return true;
            }
        }
        catch { }

        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null) return false;
            var current = focused.Current;
            if (current.ControlType == ControlType.Edit)
                return true;

            if (current.IsKeyboardFocusable &&
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out object? vpObj) &&
                vpObj is ValuePattern vp &&
                !vp.Current.IsReadOnly)
            {
                return true;
            }
        }
        catch { }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public Rect rcCaret;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _wake.Set(); } catch { }
        try { _wake.Dispose(); } catch { }
    }
}
