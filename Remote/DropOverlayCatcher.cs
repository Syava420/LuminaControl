using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LuminaControl.Remote;

/// <summary>
/// Transparent borderless drop-catcher overlay above WebView2 HWND so Windows Explorer
/// folder/file drops reach WPF DataFormats.FileDrop reliably without flicker.
/// </summary>
internal sealed class DropOverlayCatcher : IDisposable
{
    private readonly Window _owner;
    private readonly FrameworkElement _host;
    private readonly DragEventHandler _onDragEnter;
    private readonly DragEventHandler _onDragOver;
    private readonly DragEventHandler _onDrop;
    private readonly Action _onHideVisuals;
    private Window? _overlay;
    private DispatcherTimer? _guardTimer;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    public DropOverlayCatcher(
        Window owner,
        FrameworkElement host,
        DragEventHandler onDragEnter,
        DragEventHandler onDragOver,
        DragEventHandler onDrop,
        Action onHideVisuals)
    {
        _owner = owner;
        _host = host;
        _onDragEnter = onDragEnter;
        _onDragOver = onDragOver;
        _onDrop = onDrop;
        _onHideVisuals = onHideVisuals;
    }

    public bool IsCursorInsideHost()
    {
        if (!_owner.IsVisible || !GetCursorPos(out NativePoint pt))
            return false;
        Point topLeft = _host.PointToScreen(new Point(0, 0));
        var source = PresentationSource.FromVisual(_owner);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        double widthPx = _host.ActualWidth * dpiX;
        double heightPx = _host.ActualHeight * dpiY;
        return pt.X >= topLeft.X && pt.X <= topLeft.X + widthPx &&
               pt.Y >= topLeft.Y && pt.Y <= topLeft.Y + heightPx;
    }

    public void Show()
    {
        if (!_owner.IsVisible) return;
        if (_overlay == null)
        {
            _overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                ResizeMode = ResizeMode.NoResize,
                AllowDrop = true,
                Owner = _owner
            };
            _overlay.DragEnter += _onDragEnter;
            _overlay.DragOver += _onDragOver;
            _overlay.DragLeave += (_, _) =>
            {
                if (!IsCursorInsideHost()) Hide();
            };
            _overlay.Drop += _onDrop;

            _guardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _guardTimer.Tick += (_, _) =>
            {
                bool lDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool rDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;
                if ((!lDown && !rDown) || !IsCursorInsideHost()) Hide();
            };
        }

        Point topLeft = _host.PointToScreen(new Point(0, 0));
        var source = PresentationSource.FromVisual(_owner);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        _overlay.Left = topLeft.X / dpiX;
        _overlay.Top = topLeft.Y / dpiY;
        _overlay.Width = _host.ActualWidth;
        _overlay.Height = _host.ActualHeight;
        if (!_overlay.IsVisible) _overlay.Show();
        _guardTimer?.Start();
    }

    public void Hide()
    {
        try { _guardTimer?.Stop(); } catch { }
        try { _overlay?.Hide(); } catch { }
        _onHideVisuals();
    }

    public void Dispose()
    {
        try { _guardTimer?.Stop(); } catch { }
        try { _overlay?.Close(); } catch { }
    }
}
