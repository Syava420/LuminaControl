using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using LuminaControl.Remote;

namespace LuminaControl;

public class MainWindow : Window
{
    private List<IMonitor> _monitors = [];
    private readonly List<MonitorControlGroup> _controlGroups = [];
    private readonly RemoteManager? _remoteManager;
    private QrWindow? _qrWindow;
    private DropWindow? _dropWindow;
    private FinderWindow? _finderWindow;
    
    private StackPanel _monitorContainer = null!;
    private TextBlock _statusText = null!;
    private CheckBox _linkToggle = null!;
    private CheckBox _startupToggle = null!;
    private Button _refreshBtn = null!;
    private Button _remoteBtn = null!;
    private Ellipse _remoteDot = null!;
    
    private bool _isUpdatingLinked;
    private bool _isUpdatingFromRemote;
    private bool _isUpdatingStartup;
    private int _refreshGeneration;
    private readonly Func<bool, (bool Ok, string? ErrorMessage)> _onStartupChanged;

    public bool AllowClose { get; set; }

    public MainWindow(bool startWithWindows, Func<bool, (bool Ok, string? ErrorMessage)> onStartupChanged, RemoteManager? remoteManager = null)
    {
        _onStartupChanged = onStartupChanged;
        _remoteManager = remoteManager;

        // Window Configuration
        Title = "LuminaControl";
        Width = 432;
        Height = 490;
        MinWidth = 410;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        try
        {
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/LuminaControl;component/app.ico", UriKind.RelativeOrAbsolute));
        }
        catch (Exception ex)
        {
            Logger.Log($"Failed to load window icon: {ex.Message}");
        }

        // Create Visual Hierarchy
        InitializeUI(startWithWindows);

        if (_remoteManager != null)
        {
            _remoteManager.OnRemoteBrightnessRequested = HandleRemoteBrightness;
            _remoteManager.OnRefreshMonitorsRequested = () => Dispatcher.InvokeAsync(RefreshMonitors);
            _remoteManager.StateUpdated += () => Dispatcher.InvokeAsync(UpdateRemoteButtonIndicator);
            UpdateRemoteButtonIndicator();
        }
        
        // Initial Monitor Discovery
        RefreshMonitors();
    }

    private void InitializeUI(bool startWithWindows)
    {
        // Outer Border (Window Frame with Shadow)
        var windowFrame = new Border
        {
            Background = Styles.BrushBg,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(0),
            Margin = new Thickness(10) // Margin allows the drop shadow to be visible
        };

        // Drop Shadow
        var shadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 15,
            ShadowDepth = 2,
            Opacity = 0.55
        };
        windowFrame.Effect = shadow;

        // Main Grid
        var mainGrid = new Grid();
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) }); // Title Bar
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Content
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) }); // Bottom Controls

        // 1. TITLE BAR
        var titleBar = new Grid
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1C)),
            SnapsToDevicePixels = true
        };
        
        var titleBarClip = new Border
        {
            Background = titleBar.Background,
            CornerRadius = new CornerRadius(11, 11, 0, 0)
        };
        
        // Drag support
        titleBarClip.MouseDown += (s, e) =>
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                DragMove();
            }
        };

        var titleBarContent = new Grid();
        titleBarContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBarContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Title Text & Glow Indicator
        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        
        var dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = Styles.BrushAccent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        
        var dotGlow = new DropShadowEffect
        {
            Color = Color.FromRgb(0x63, 0x66, 0xF1),
            BlurRadius = 10,
            ShadowDepth = 0,
            Opacity = 0.95
        };
        dot.Effect = dotGlow;

        var titleText = new TextBlock
        {
            Text = "LuminaControl",
            FontFamily = Styles.MainFont,
            FontSize = 13,
            Foreground = Styles.BrushText,
            VerticalAlignment = VerticalAlignment.Center
        };
        
        titleStack.Children.Add(dot);
        titleStack.Children.Add(titleText);
        titleBarContent.Children.Add(titleStack);

        // Control Buttons Stack (Minimize, Close)
        var controlStack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        
        var minBtn = new Button { Content = "—" };
        Styles.StyleMinButton(minBtn);
        minBtn.Click += (s, e) => Hide();

        var closeBtn = new Button { Content = "✕" };
        Styles.StyleCloseButton(closeBtn);
        closeBtn.Click += (s, e) => Hide(); // Minimize to tray instead of close

        controlStack.Children.Add(minBtn);
        controlStack.Children.Add(closeBtn);
        Grid.SetColumn(controlStack, 1);
        titleBarContent.Children.Add(controlStack);

        titleBarClip.Child = titleBarContent;
        mainGrid.Children.Add(titleBarClip);

        // 2. MAIN CONTENT (Scrollable Monitor Cards)
        var contentGrid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Monitor list

        // Header row (title left + Remote QR button right)
        var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerStack = new StackPanel
        {
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var headerTitle = new TextBlock
        {
            Text = "Яркость экранов",
            FontFamily = Styles.MainFont,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = Styles.BrushText,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _statusText = new TextBlock
        {
            Text = "Поиск подключенных мониторов...",
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Styles.BrushTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        headerStack.Children.Add(headerTitle);
        headerStack.Children.Add(_statusText);
        headerRow.Children.Add(headerStack);

        _remoteDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Styles.BrushTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        var remoteBtnContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        remoteBtnContent.Children.Add(_remoteDot);
        remoteBtnContent.Children.Add(new TextBlock
        {
            Text = "Пульт",
            FontFamily = Styles.MainFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        });
        _remoteBtn = new Button
        {
            Content = remoteBtnContent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_remoteBtn);
        _remoteBtn.Padding = new Thickness(11, 7, 11, 7);
        _remoteBtn.Click += (s, e) => OpenQrWindow();

        var dropBtn = new Button
        {
            Content = "Файлы",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Обмен файлами и текстом с телефоном"
        };
        Styles.StyleActionButton(dropBtn);
        dropBtn.Padding = new Thickness(10, 7, 10, 7);
        dropBtn.Click += (s, e) => OpenDropWindow();

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        headerActions.Children.Add(dropBtn);
        headerActions.Children.Add(_remoteBtn);

        Grid.SetColumn(headerActions, 1);
        headerRow.Children.Add(headerActions);

        contentGrid.Children.Add(headerRow);

        // ScrollViewer for monitor list
        var scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 4, 0, 0)
        };
        Styles.StyleDarkScrollViewer(scrollViewer);
        _monitorContainer = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
        scrollViewer.Content = _monitorContainer;
        
        Grid.SetRow(scrollViewer, 1);
        contentGrid.Children.Add(scrollViewer);

        Grid.SetRow(contentGrid, 1);
        mainGrid.Children.Add(contentGrid);

        // 3. BOTTOM PANEL (Options & Refresh)
        var bottomBar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1C)),
            CornerRadius = new CornerRadius(0, 0, 11, 11),
            Padding = new Thickness(16, 0, 16, 0),
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(0, 1, 0, 0)
        };

        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Toggles stack
        var togglesStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        
        _linkToggle = new CheckBox
        {
            Content = "Связать",
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Styles.BrushTextMuted,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Styles.StyleCheckBoxAsSwitch(_linkToggle);
        _linkToggle.Checked += (s, e) => PushMonitorSnapshot(broadcast: true);
        _linkToggle.Unchecked += (s, e) => PushMonitorSnapshot(broadcast: true);

        _startupToggle = new CheckBox
        {
            Content = "Автозапуск",
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Styles.BrushTextMuted,
            IsChecked = startWithWindows,
            VerticalAlignment = VerticalAlignment.Center
        };
        Styles.StyleCheckBoxAsSwitch(_startupToggle);
        _startupToggle.Checked += (s, e) => HandleStartupToggleChanged(true);
        _startupToggle.Unchecked += (s, e) => HandleStartupToggleChanged(false);

        togglesStack.Children.Add(_linkToggle);
        togglesStack.Children.Add(_startupToggle);
        bottomGrid.Children.Add(togglesStack);

        // Refresh Button
        _refreshBtn = new Button
        {
            Content = "Обновить",
            VerticalAlignment = VerticalAlignment.Center
        };
        Styles.StyleActionButton(_refreshBtn);
        _refreshBtn.Padding = new Thickness(12, 7, 12, 7);
        _refreshBtn.Click += (s, e) => RefreshMonitors();
        
        Grid.SetColumn(_refreshBtn, 1);
        bottomGrid.Children.Add(_refreshBtn);

        bottomBar.Child = bottomGrid;
        Grid.SetRow(bottomBar, 2);
        mainGrid.Children.Add(bottomBar);

        windowFrame.Child = mainGrid;
        Content = windowFrame;
    }

    private async void RefreshMonitors()
    {
        int generation = ++_refreshGeneration;
        _refreshBtn.IsEnabled = false;
        _statusText.Text = "Сканирование дисплеев...";

        var discovered = await Task.Run(MonitorManager.DiscoverMonitors);

        Dispatcher.Invoke(() =>
        {
            if (generation != _refreshGeneration) return;

            _monitorContainer.Children.Clear();
            _controlGroups.Clear();
            _monitors = discovered;
            if (_monitors.Count == 0)
            {
                _statusText.Text = "Мониторы не найдены.";
                var noMonitorsLbl = new TextBlock
                {
                    Text = "Не найдено мониторов с поддержкой DDC/CI или WMI.",
                    Foreground = Styles.BrushTextMuted,
                    FontFamily = Styles.MainFont,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 40, 0, 0),
                    TextAlignment = TextAlignment.Center
                };
                _monitorContainer.Children.Add(noMonitorsLbl);
            }
            else
            {
                _statusText.Text = $"Найдено экранов: {_monitors.Count}";
                foreach (var monitor in _monitors)
                {
                    CreateMonitorWidget(monitor);
                }
            }

            PushMonitorSnapshot(broadcast: true);
            _remoteManager?.DisplayGamma.ReapplyAll();
            _refreshBtn.IsEnabled = true;
        });
    }

    private void CreateMonitorWidget(IMonitor monitor)
    {
        var card = new Border
        {
            Background = Styles.BrushCard,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 8, 0, 8)
        };
        
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Monitor Header (Name & Value)
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = monitor.Name,
            FontFamily = Styles.MainFont,
            FontSize = 13,
            Foreground = Styles.BrushText,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        headerGrid.Children.Add(nameText);

        var valueText = new TextBlock
        {
            Text = "--%",
            FontFamily = Styles.MainFont,
            FontSize = 13,
            Foreground = Styles.BrushAccent,
            FontWeight = FontWeights.Bold
        };
        Grid.SetColumn(valueText, 1);
        headerGrid.Children.Add(valueText);

        grid.Children.Add(headerGrid);

        // Slider (-60..100: below 0 dims smoothly via GPU gamma while keeping hardware at 0)
        var slider = new ModernSlider { Minimum = -60, Maximum = 100, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(slider, 1);
        grid.Children.Add(slider);

        card.Child = grid;
        _monitorContainer.Children.Add(card);

        // Initialize control group logic
        var controlGroup = new MonitorControlGroup(monitor, slider, valueText, _remoteManager?.DisplayGamma);
        _controlGroups.Add(controlGroup);

        // Set current value
        if (monitor.IsInternal)
        {
            int hwBrightness = monitor.GetBrightness();
            int swDim = hwBrightness <= 0 ? (_remoteManager?.DisplayGamma.GetMonitorSoftwareDim(monitor.DeviceName) ?? 0) : 0;
            int effective = swDim > 0 ? -swDim : hwBrightness;
            slider.Value = effective;
            valueText.Text = FormatBrightnessLabel(effective);
        }
        else
        {
            Task.Run(() =>
            {
                int hwBrightness = monitor.GetBrightness();
                int swDim = hwBrightness <= 0 ? (_remoteManager?.DisplayGamma.GetMonitorSoftwareDim(monitor.DeviceName) ?? 0) : 0;
                int effective = swDim > 0 ? -swDim : hwBrightness;
                Dispatcher.Invoke(() =>
                {
                    if (!_controlGroups.Contains(controlGroup)) return;
                    _isUpdatingLinked = true;
                    _isUpdatingFromRemote = true;
                    slider.Value = effective;
                    valueText.Text = FormatBrightnessLabel(effective);
                    _isUpdatingFromRemote = false;
                    _isUpdatingLinked = false;
                    PushMonitorSnapshot(broadcast: true);
                });
            });
        }

        // Handle slider updates & linked mode
        slider.ValueChanged += (s, e) =>
        {
            int newValue = (int)Math.Round(slider.Value);
            valueText.Text = FormatBrightnessLabel(newValue);

            if (_isUpdatingLinked) return;

            if (_linkToggle.IsChecked == true)
            {
                _isUpdatingLinked = true;
                int delta = newValue - (int)Math.Round(e.OldValue);
                
                foreach (var group in _controlGroups)
                {
                    if (group != controlGroup)
                    {
                        int targetVal = Math.Clamp((int)Math.Round(group.Slider.Value) + delta, -60, 100);
                        group.Slider.Value = targetVal;
                        group.UpdateBrightness(targetVal);
                    }
                }
                _isUpdatingLinked = false;
            }

            controlGroup.UpdateBrightness(newValue);
            bool shouldBroadcast = !_isUpdatingFromRemote || (_linkToggle.IsChecked == true && _controlGroups.Count > 1);
            PushMonitorSnapshot(broadcast: shouldBroadcast);
        };
    }

    private static string FormatBrightnessLabel(int val) => val < 0 ? $"🌙 {val}%" : $"{val}%";

    private void HandleStartupToggleChanged(bool enable)
    {
        if (_isUpdatingStartup) return;

        var (ok, errorMessage) = _onStartupChanged(enable);
        if (!ok)
        {
            _isUpdatingStartup = true;
            _startupToggle.IsChecked = !enable;
            _isUpdatingStartup = false;
            _statusText.Text = "Не удалось изменить автозапуск";
            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                MessageBox.Show(this, errorMessage, "LuminaControl — Автозапуск", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else
        {
            _statusText.Text = enable ? "Автозапуск включён (с правами)" : "Автозапуск отключён";
        }
    }

    public void OpenQrWindow()
    {
        if (_remoteManager == null) return;

        if (_qrWindow == null)
        {
            _qrWindow = new QrWindow(_remoteManager);
            _qrWindow.Closed += (_, _) => _qrWindow = null;
            _qrWindow.Show();
        }
        else
        {
            if (!_qrWindow.IsVisible) _qrWindow.Show();
            _qrWindow.Activate();
            _qrWindow.Focus();
        }
    }

    public void OpenDropWindow()
    {
        if (_remoteManager == null) return;

        if (_dropWindow == null)
        {
            _dropWindow = new DropWindow(_remoteManager, OpenFinderWindow);
            _dropWindow.Closed += (_, _) => _dropWindow = null;
            _dropWindow.Show();
        }
        else
        {
            if (!_dropWindow.IsVisible) _dropWindow.Show();
            _dropWindow.Activate();
            _dropWindow.Focus();
        }
    }

    public void OpenFinderWindow()
    {
        if (_remoteManager == null) return;

        if (_finderWindow == null)
        {
            _finderWindow = new FinderWindow(_remoteManager);
            _finderWindow.Closed += (_, _) => _finderWindow = null;
            _finderWindow.Show();
        }
        else
        {
            if (!_finderWindow.IsVisible) _finderWindow.Show();
            _finderWindow.Activate();
            _finderWindow.Focus();
        }
    }

    private void UpdateRemoteButtonIndicator()
    {
        if (_remoteManager == null || _remoteDot == null) return;

        if (!_remoteManager.Config.Enabled)
        {
            _remoteDot.Fill = Styles.BrushTextMuted;
        }
        else if (!string.IsNullOrEmpty(_remoteManager.Server.LastError))
        {
            _remoteDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        }
        else if (_remoteManager.Server.IsRunning)
        {
            _remoteDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        }
        else
        {
            _remoteDot.Fill = Styles.BrushTextMuted;
        }
    }

    private void PushMonitorSnapshot(bool broadcast)
    {
        if (_remoteManager == null) return;

        var list = _controlGroups
            .Select(g => new MonitorStateDto(
                g.Monitor.Id,
                g.Monitor.Name,
                g.Monitor.IsInternal,
                (int)Math.Round(g.Slider.Value)))
            .ToList();

        _remoteManager.UpdateMonitorsSnapshot(list, _linkToggle.IsChecked == true, broadcast);
    }

    private void HandleRemoteBrightness(string id, int value)
    {
        int clamped = Math.Clamp(value, -60, 100);
        Dispatcher.InvokeAsync(() =>
        {
            if (_controlGroups.Count == 0) return;

            IEnumerable<MonitorControlGroup> targets = string.Equals(id, "__all__", StringComparison.Ordinal)
                ? _controlGroups
                : _controlGroups.Where(g => string.Equals(g.Monitor.Id, id, StringComparison.Ordinal));

            if (!targets.Any() && string.IsNullOrEmpty(id))
            {
                targets = [_controlGroups[0]];
            }

            _isUpdatingFromRemote = true;
            try
            {
                foreach (var group in targets)
                {
                    if ((int)Math.Round(group.Slider.Value) != clamped)
                    {
                        group.Slider.Value = clamped;
                    }
                    else
                    {
                        group.UpdateBrightness(clamped);
                    }
                }
            }
            finally
            {
                _isUpdatingFromRemote = false;
            }
        });
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _qrWindow?.Close();
            _dropWindow?.Close();
            _finderWindow?.Close();
            base.OnClosing(e);
        }
    }
}

internal class MonitorControlGroup
{
    public IMonitor Monitor { get; }
    public ModernSlider Slider { get; }
    public TextBlock ValueText { get; }

    private readonly DisplayGammaController? _gamma;
    private readonly DispatcherTimer _debounceTimer;
    private int _targetBrightness;
    private int _lastHardwareWrite = -1;
    
    private readonly object _lockObj = new();
    private bool _isWriting;
    private int _pendingBrightness = int.MinValue;

    public MonitorControlGroup(IMonitor monitor, ModernSlider slider, TextBlock valueText, DisplayGammaController? gamma = null)
    {
        Monitor = monitor;
        Slider = slider;
        ValueText = valueText;
        _gamma = gamma;

        _debounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(45)
        };
        _debounceTimer.Tick += DebounceTimer_Tick;
    }

    public void UpdateBrightness(int value)
    {
        _targetBrightness = Math.Clamp(value, -60, 100);
        if (_targetBrightness < 0)
        {
            _gamma?.SetMonitorSoftwareDim(Monitor.DeviceName, -_targetBrightness);
        }
        else
        {
            _gamma?.SetMonitorSoftwareDim(Monitor.DeviceName, 0);
        }

        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void DebounceTimer_Tick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        int hwTarget = Math.Max(0, _targetBrightness);
        if (hwTarget == 0 && _lastHardwareWrite == 0)
        {
            return;
        }

        lock (_lockObj)
        {
            if (_isWriting)
            {
                _pendingBrightness = hwTarget;
                return;
            }
            _isWriting = true;
        }

        StartWriteTask(hwTarget);
    }

    private void StartWriteTask(int hwVal)
    {
        if (Monitor.IsInternal)
        {
            try
            {
                Monitor.SetBrightness(hwVal);
                _lastHardwareWrite = hwVal;
            }
            catch (Exception ex)
            {
                Logger.Log($"MonitorControlGroup({Monitor.Name}): Synchronous internal write FAILED: {ex.Message}");
            }
            finally
            {
                FinishWriteStep(dispatchOnUi: false);
            }
        }
        else
        {
            Task.Run(() =>
            {
                try
                {
                    Monitor.SetBrightness(hwVal);
                    _lastHardwareWrite = hwVal;
                }
                catch (Exception ex)
                {
                    Logger.Log($"MonitorControlGroup({Monitor.Name}): Background write FAILED: {ex.Message}");
                }
                finally
                {
                    FinishWriteStep(dispatchOnUi: true);
                }
            });
        }
    }

    private void FinishWriteStep(bool dispatchOnUi)
    {
        int nextVal = int.MinValue;
        lock (_lockObj)
        {
            if (_pendingBrightness != int.MinValue)
            {
                nextVal = _pendingBrightness;
                _pendingBrightness = int.MinValue;
            }
            else
            {
                _isWriting = false;
            }
        }

        if (nextVal != int.MinValue)
        {
            if (dispatchOnUi)
                Application.Current.Dispatcher.Invoke(() => StartWriteTask(nextVal));
            else
                StartWriteTask(nextVal);
        }
    }
}
