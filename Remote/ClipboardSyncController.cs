using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LuminaControl.Remote;

/// <summary>
/// Watches Windows clipboard changes and applies incoming text from the phone without echo loops.
/// </summary>
public sealed class ClipboardSyncController : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const int MaxSyncChars = 32_768;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private readonly Func<bool> _isEnabled;
    private readonly Action<string> _onLocalClipboardChanged;
    private HwndSource? _hwndSource;
    private string _lastText = string.Empty;
    private long _suppressUntilMs;
    private bool _disposed;

    public ClipboardSyncController(Func<bool> isEnabled, Action<string> onLocalClipboardChanged)
    {
        _isEnabled = isEnabled;
        _onLocalClipboardChanged = onLocalClipboardChanged;
        Application.Current?.Dispatcher?.BeginInvoke(InitListener);
    }

    private void InitListener()
    {
        if (_disposed || _hwndSource != null) return;
        try
        {
            var parameters = new HwndSourceParameters("LuminaClipboardSink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0
            };
            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);
            AddClipboardFormatListener(_hwndSource.Handle);
        }
        catch (Exception ex)
        {
            Logger.Log($"ClipboardSync: failed to init listener: {ex.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate && !_disposed && _isEnabled())
        {
            long now = Environment.TickCount64;
            if (now >= _suppressUntilMs)
            {
                TryReadAndNotify();
            }
        }
        return IntPtr.Zero;
    }

    private void TryReadAndNotify()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            string text = Clipboard.GetText();
            if (string.IsNullOrEmpty(text) || text.Length > MaxSyncChars) return;
            if (string.Equals(text, _lastText, StringComparison.Ordinal)) return;

            _lastText = text;
            _onLocalClipboardChanged(text);
        }
        catch
        {
            // Clipboard can be briefly locked by another process.
        }
    }

    public void ApplyFromPhone(string text)
    {
        if (_disposed || !_isEnabled() || string.IsNullOrEmpty(text) || text.Length > MaxSyncChars)
            return;

        Application.Current?.Dispatcher?.BeginInvoke(() =>
        {
            try
            {
                if (string.Equals(text, _lastText, StringComparison.Ordinal)) return;
                _lastText = text;
                _suppressUntilMs = Environment.TickCount64 + 900;
                Clipboard.SetText(text);
            }
            catch
            {
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Application.Current?.Dispatcher?.BeginInvoke(() =>
        {
            try
            {
                if (_hwndSource != null)
                {
                    RemoveClipboardFormatListener(_hwndSource.Handle);
                    _hwndSource.RemoveHook(WndProc);
                    _hwndSource.Dispose();
                    _hwndSource = null;
                }
            }
            catch { }
        });
    }
}
