using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows;
using LuminaControl.Remote;
using LuminaControl.Remote.Rgb;

namespace LuminaControl;

public static class Program
{
    private static Mutex? _instanceMutex;
    private static EventWaitHandle? _restoreEvent;
    private static RegisteredWaitHandle? _restoreWaitHandle;
    private static System.Windows.Forms.NotifyIcon? _notifyIcon;
    private static MainWindow? _mainWindow;
    private static RemoteManager? _remoteManager;
    private static MonitorPowerWatcher? _monitorPowerWatcher;
    private static Icon? _trayIcon;

    [STAThread]
    public static void Main()
    {
        // Initialize WinForms visual styles for ContextMenuStrip stability
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.CatchException);

        try
        {
            string[] args = Environment.GetCommandLineArgs();
            bool waitRestart = args.Any(a => a.Equals("--restart-wait", StringComparison.OrdinalIgnoreCase));

            // 1. Single Instance Check using Mutex & Restore Event
            const string restoreEventName = "LuminaControl_RestoreWindow_Event";
            bool isNewInstance = false;
            int waitAttempts = waitRestart ? 40 : 1;
            for (int i = 0; i < waitAttempts; i++)
            {
                _instanceMutex?.Dispose();
                _instanceMutex = new Mutex(true, "LuminaControl_SingleInstance_Mutex_Key", out isNewInstance);
                if (isNewInstance)
                    break;
                if (i + 1 < waitAttempts)
                    Thread.Sleep(150);
            }

            if (!isNewInstance)
            {
                // Signal running instance to show/restore its window
                try
                {
                    using var evt = EventWaitHandle.OpenExisting(restoreEventName);
                    evt.Set();
                }
                catch { }
                return;
            }

            Logger.Init();
            Logger.Log("App starting on modern .NET 8...");

            // Keep wait handle referenced for the lifetime of the app so GC never drops restore notifications.
            _restoreEvent = new EventWaitHandle(false, EventResetMode.AutoReset, restoreEventName);
            _restoreWaitHandle = ThreadPool.RegisterWaitForSingleObject(_restoreEvent, (state, timedOut) =>
            {
                Application.Current?.Dispatcher?.BeginInvoke(() => RestoreWindow());
            }, null, -1, false);

            // 2. Initialize WPF Application
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Global Exception Handlers
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Logger.Log($"GLOBAL UNHANDLED EXCEPTION: {e.ExceptionObject}");
            };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Logger.Log($"DISPATCHER UNHANDLED EXCEPTION: {e.Exception}");
                e.Handled = true;
            };
            System.Windows.Forms.Application.ThreadException += (s, e) =>
            {
                Logger.Log($"WINFORMS THREAD EXCEPTION: {e.Exception}");
            };

            // 3. Get Current Startup Settings and Check if Minimized
            bool startWithWindows = StartupManager.IsStartupEnabled();
            bool startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

            // 4. Start Remote Manager & Create Main Window
            _remoteManager = new RemoteManager();
            _mainWindow = new MainWindow(startWithWindows, StartupManager.SetStartupEnabled, _remoteManager);
            if (!startMinimized)
            {
                _mainWindow.Show();
            }

            // 5. Setup System Tray Icon & Monitor Power Watcher on main UI STA loop
            SetupTrayIcon(app);
            _remoteManager.Server.WendyBridge.IncomingNotification += (title, body) =>
            {
                try
                {
                    if (!_remoteManager.Server.WendyBridge.SoundEnabled)
                        return;
                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        _notifyIcon?.ShowBalloonTip(
                            4000,
                            string.IsNullOrWhiteSpace(title) ? "WendyDrop" : title,
                            string.IsNullOrWhiteSpace(body) ? "Новое сообщение" : body,
                            System.Windows.Forms.ToolTipIcon.Info
                        );
                    });
                }
                catch { }
            };
            _monitorPowerWatcher = new MonitorPowerWatcher(displayOn =>
                _remoteManager?.Rgb.HandleSystemDisplayPowerChanged(displayOn));

            // 6. Run Application Event Loop
            app.Run();

            // 7. Cleanup on Exit
            _monitorPowerWatcher?.Dispose();
            _monitorPowerWatcher = null;
            _remoteManager?.Dispose();
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            _trayIcon?.Dispose();
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                try { _instanceMutex.Dispose(); } catch { }
                _instanceMutex = null;
            }
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LuminaControl_Error.txt"), ex.ToString());
            }
            catch { }
            MessageBox.Show($"Критическая ошибка при запуске:\n{ex}", "LuminaControl Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void SetupTrayIcon(Application app)
    {
        _notifyIcon = new System.Windows.Forms.NotifyIcon();
        _notifyIcon.Text = "LuminaControl — Яркость и Файлы";
        _trayIcon = GetTrayIcon();
        _notifyIcon.Icon = _trayIcon;
        _notifyIcon.Visible = true;

        // Double click restores the window
        _notifyIcon.DoubleClick += (s, e) => RestoreWindow();
        
        // Left click restores the window as well (convenient for user)
        _notifyIcon.Click += (s, e) =>
        {
            if (e is System.Windows.Forms.MouseEventArgs mouseArgs && mouseArgs.Button == System.Windows.Forms.MouseButtons.Left)
            {
                RestoreWindow();
            }
        };

        // Context Menu with Dark Theme
        var contextMenu = new System.Windows.Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            BackColor = System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C),
            ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6),
            Font = new System.Drawing.Font("Segoe UI", 9f),
            Renderer = new DarkMenuRenderer()
        };
        
        var openItem = new System.Windows.Forms.ToolStripMenuItem("Открыть LuminaControl");
        openItem.Click += (s, e) => RestoreWindow();
        openItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var remoteItem = new System.Windows.Forms.ToolStripMenuItem("Пульт с телефона (QR)");
        remoteItem.Click += (s, e) => Application.Current?.Dispatcher?.Invoke(() => _mainWindow?.OpenQrWindow());
        remoteItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var dropItem = new System.Windows.Forms.ToolStripMenuItem("Файлы / Дроп");
        dropItem.Click += (s, e) => Application.Current?.Dispatcher?.Invoke(() => _mainWindow?.OpenDropWindow());
        dropItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var findItem = new System.Windows.Forms.ToolStripMenuItem("Найти телефон");
        findItem.Click += (s, e) => Application.Current?.Dispatcher?.Invoke(() => _mainWindow?.OpenFinderWindow());
        findItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var adbShotItem = new System.Windows.Forms.ToolStripMenuItem("Скриншот телефона (ADB)");
        adbShotItem.Click += (s, e) => _ = CapturePhoneScreenshotToClipboardFromTrayAsync();
        adbShotItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var adminItem = new System.Windows.Forms.ToolStripMenuItem(
            StartupManager.IsElevated() ? "Перезапустить" : "Перезапустить от админа"
        );
        adminItem.Click += (s, e) =>
        {
            if (TryLaunchRestartProcess(!StartupManager.IsElevated(), out _))
                ShutdownForRestart();
        };
        adminItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (s, e) => ShutdownForRestart();
        exitItem.ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6);

        contextMenu.Items.Add(openItem);
        contextMenu.Items.Add(remoteItem);
        contextMenu.Items.Add(dropItem);
        contextMenu.Items.Add(findItem);
        contextMenu.Items.Add(adbShotItem);
        if (_remoteManager != null)
        {
            RgbTrayMenu.AttachToMenu(contextMenu, _remoteManager.Rgb, OpenRgbEditorWindow);
        }
        contextMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        contextMenu.Items.Add(adminItem);
        contextMenu.Items.Add(exitItem);

        _notifyIcon.BalloonTipClicked += (s, e) => Application.Current?.Dispatcher?.Invoke(() => _mainWindow?.OpenDropWindow());
        _notifyIcon.ContextMenuStrip = contextMenu;
        Logger.Log("Tray icon initialized");
    }

    private static Icon GetTrayIcon()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && System.IO.File.Exists(exePath))
            {
                var assoc = Icon.ExtractAssociatedIcon(exePath);
                if (assoc != null) return assoc;
            }
        }
        catch { }

        try
        {
            string localIco = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
            if (System.IO.File.Exists(localIco))
            {
                return new Icon(localIco);
            }
        }
        catch { }

        return GenerateTrayIcon();
    }

    private static Icon GenerateTrayIcon()
    {
        try
        {
            // Fallback: Generate a crisp white minimalist sun icon in memory
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                // Crisp light off-white color (clearly visible on dark taskbars)
                using var pen = new Pen(Color.FromArgb(0xF3, 0xF4, 0xF6), 2.5f);
                
                // Draw sun center
                g.DrawEllipse(pen, 10, 10, 12, 12);

                // Draw rays
                int cx = 16, cy = 16;
                double r1 = 9.0;
                double r2 = 13.0;
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4;
                    float x1 = (float)(cx + r1 * Math.Cos(angle));
                    float y1 = (float)(cy + r1 * Math.Sin(angle));
                    float x2 = (float)(cx + r2 * Math.Cos(angle));
                    float y2 = (float)(cy + r2 * Math.Sin(angle));
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
            }
            
            // Create valid icon handle
            IntPtr hIcon = bmp.GetHicon();
            return Icon.FromHandle(hIcon);
        }
        catch (Exception ex)
        {
            Logger.Log($"Failed to generate tray icon: {ex.Message}");
            return SystemIcons.Application; // Fallback
        }
    }

    private static void RestoreWindow()
    {
        if (_mainWindow == null) return;

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    private static async System.Threading.Tasks.Task CapturePhoneScreenshotToClipboardFromTrayAsync()
    {
        if (_remoteManager == null) return;
        var res = await _remoteManager.Adb.CaptureToClipboardOrDropAsync(_remoteManager.Drop).ConfigureAwait(false);

        Application.Current?.Dispatcher?.BeginInvoke(() =>
        {
            _notifyIcon?.ShowBalloonTip(2500, "LuminaControl · ADB", res.Message, System.Windows.Forms.ToolTipIcon.Info);
        });
    }

    private static void OpenRgbEditorWindow()
    {
        if (_remoteManager == null) return;
        if (!_remoteManager.Server.IsRunning)
            _remoteManager.SetEnabled(true);

        int port = _remoteManager.Server.ActualPort > 0
            ? _remoteManager.Server.ActualPort
            : _remoteManager.Config.Port;
        string token = _remoteManager.Config.Token;
        string url = $"http://127.0.0.1:{port}/rgb?token={Uri.EscapeDataString(token)}";
        BrowserLauncher.OpenWebUi(url);
    }

    public static bool TryLaunchRestartProcess(bool elevated, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !System.IO.File.Exists(exePath))
            {
                errorMessage = "Не найден исполняемый файл приложения";
                return false;
            }

            var psi = new ProcessStartInfo(exePath)
            {
                Arguments = "--minimized --restart-wait",
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = true
            };
            if (elevated && !StartupManager.IsElevated())
            {
                psi.Verb = "runas";
            }

            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = "Запрос прав администратора (UAC) отменён на ПК";
            return false;
        }
        catch (Exception ex)
        {
            Logger.Log($"Restart failed: {ex.Message}");
            errorMessage = $"Ошибка перезапуска: {ex.Message}";
            return false;
        }
    }

    public static void ShutdownForRestart()
    {
        void DoExit()
        {
            try { _monitorPowerWatcher?.Dispose(); _monitorPowerWatcher = null; } catch { }
            try { _remoteManager?.Dispose(); } catch { }
            try
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                }
                _trayIcon?.Dispose();
            }
            catch { }
            try
            {
                if (_instanceMutex != null)
                {
                    _instanceMutex.ReleaseMutex();
                    _instanceMutex.Dispose();
                    _instanceMutex = null;
                }
            }
            catch { }

            if (_mainWindow != null)
                _mainWindow.AllowClose = true;

            Application.Current?.Shutdown();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            dispatcher.InvokeAsync(DoExit);
        else
            DoExit();
    }
}

internal class DarkColorTable : System.Windows.Forms.ProfessionalColorTable
{
    public override System.Drawing.Color ToolStripDropDownBackground => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color ImageMarginGradientBegin => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color ImageMarginGradientMiddle => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color ImageMarginGradientEnd => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color MenuBorder => System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35);
    public override System.Drawing.Color MenuItemBorder => System.Drawing.Color.Transparent;
    public override System.Drawing.Color MenuItemSelected => System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35);
    public override System.Drawing.Color MenuItemSelectedGradientBegin => System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35);
    public override System.Drawing.Color MenuItemSelectedGradientEnd => System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35);
    public override System.Drawing.Color MenuItemPressedGradientBegin => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color MenuItemPressedGradientEnd => System.Drawing.Color.FromArgb(0x16, 0x18, 0x1C);
    public override System.Drawing.Color SeparatorDark => System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35);
    public override System.Drawing.Color SeparatorLight => System.Drawing.Color.Transparent;
}

internal class DarkMenuRenderer : System.Windows.Forms.ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable()) { }

    protected override void OnRenderItemText(System.Windows.Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6); // Always light text
        base.OnRenderItemText(e);
    }
    
    protected override void OnRenderToolStripBorder(System.Windows.Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(0x2A, 0x2F, 0x35), 1);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
}
