using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace LuminaControl.Remote;

/// <summary>
/// Watches Windows clipboard changes and applies incoming text/images from the phone without echo loops.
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

    private static ClipboardSyncController? _activeInstance;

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
        Interlocked.Exchange(ref _activeInstance, this);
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

        TrySetTextWithRetry(text, suppressEcho: true, skipIfUnchanged: true);
    }

    public static bool TrySetTextWithRetry(string text, bool suppressEcho = true, bool skipIfUnchanged = false)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var app = Application.Current;
        if (app?.Dispatcher == null) return false;

        bool RunOnDispatcher()
        {
            var inst = Volatile.Read(ref _activeInstance);
            if (skipIfUnchanged && inst != null && string.Equals(text, inst._lastText, StringComparison.Ordinal))
                return true;

            if (suppressEcho && inst != null)
            {
                inst._lastText = text;
                inst._suppressUntilMs = Environment.TickCount64 + 1000;
            }

            return ExecuteClipboardRetry(() => Clipboard.SetDataObject(text, true));
        }

        if (app.Dispatcher.CheckAccess())
            return RunOnDispatcher();

        return app.Dispatcher.Invoke(RunOnDispatcher);
    }

    public static bool TrySetImagePngWithRetry(byte[] pngBytes)
    {
        if (pngBytes == null || pngBytes.Length == 0) return false;
        var app = Application.Current;
        if (app?.Dispatcher == null) return false;

        bool RunOnDispatcher()
        {
            try
            {
                var bitmap = new BitmapImage();
                using (var decodeStream = new MemoryStream(pngBytes, writable: false))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = decodeStream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                }

                var inst = Volatile.Read(ref _activeInstance);
                if (inst != null)
                {
                    inst._suppressUntilMs = Environment.TickCount64 + 1000;
                }

                return ExecuteClipboardRetry(() =>
                {
                    var dataObj = new DataObject();
                    dataObj.SetData(DataFormats.Bitmap, bitmap, autoConvert: true);
                    dataObj.SetData("PNG", new MemoryStream(pngBytes, writable: false), autoConvert: false);
                    Clipboard.SetDataObject(dataObj, true);
                });
            }
            catch (Exception ex)
            {
                Logger.Log($"ClipboardSync: TrySetImagePngWithRetry failed: {ex.Message}");
                return false;
            }
        }

        if (app.Dispatcher.CheckAccess())
            return RunOnDispatcher();

        return app.Dispatcher.Invoke(RunOnDispatcher);
    }

    private static bool ExecuteClipboardRetry(Action action)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                action();
                return true;
            }
            catch (COMException) when (attempt < 5)
            {
                Thread.Sleep(35);
            }
            catch (Exception ex)
            {
                Logger.Log($"ClipboardSync: clipboard write error: {ex.Message}");
                return false;
            }
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.CompareExchange(ref _activeInstance, null, this);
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
