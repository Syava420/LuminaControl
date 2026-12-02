using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace LuminaControl.Remote;

/// <summary>
/// Clean dark WPF window to ring, stop, locate, or open the web console for the paired phone.
/// </summary>
public sealed class FinderWindow : Window
{
    private readonly RemoteManager _remote;
    private readonly DispatcherTimer _pollTimer;

    private Border _pairCard = null!;
    private StackPanel _consolePanel = null!;
    private TextBox _codeInput = null!;
    private Button _togglePairBtn = null!;
    private Ellipse _deviceDot = null!;
    private TextBlock _deviceNameLabel = null!;
    private TextBlock _deviceMetaLabel = null!;
    private TextBlock _batteryBadge = null!;
    private TextBlock _toastLabel = null!;
    private TextBlock _locLabel = null!;
    private Button _ringBtn = null!;
    private Button _stopBtn = null!;
    private Button _openMapBtn = null!;
    private TextBox _msgInput = null!;
    private TextBox _phoneInput = null!;
    private TextBlock _msgStateLabel = null!;
    private TextBlock _replyLabel = null!;
    private Button _clearMsgBtn = null!;
    private Button _streamAudioBtn = null!;
    private Button _archiveBtn = null!;
    private bool _audioStreaming;
    private double _lastLat;
    private double _lastLng;
    private bool _hasCoords;
    private bool _showPairEditor;

    public FinderWindow(RemoteManager remote)
    {
        _remote = remote;
        Title = "Найти устройство — LuminaControl";
        Width = 416;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;

        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/LuminaControl;component/app.ico", UriKind.RelativeOrAbsolute));
        }
        catch { }

        _showPairEditor = string.IsNullOrWhiteSpace(_remote.Config.FinderRoomKey);
        BuildUi();
        SyncPairVisibility();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pollTimer.Tick += async (_, _) => await RefreshCloudStatusAsync();
        _pollTimer.Start();
        Closed += (_, _) => _pollTimer.Stop();

        Loaded += async (_, _) => await RefreshCloudStatusAsync();
    }

    private void BuildUi()
    {
        var frame = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x17)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x2B, 0x36)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(10),
            Padding = new Thickness(18, 14, 18, 18),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.58
            }
        };

        var root = new StackPanel();
        frame.Child = root;

        // Header
        var head = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        };

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Локатор устройств",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold
        });
        head.Children.Add(titleStack);

        var headRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _togglePairBtn = new Button
        {
            Content = "Сменить код",
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_togglePairBtn);
        _togglePairBtn.Padding = new Thickness(10, 5, 10, 5);
        _togglePairBtn.FontSize = 11;
        _togglePairBtn.Click += (_, _) =>
        {
            _showPairEditor = !_showPairEditor;
            SyncPairVisibility();
        };
        headRight.Children.Add(_togglePairBtn);

        var closeBtn = new Button { Content = "✕", Cursor = Cursors.Hand };
        Styles.StyleCloseButton(closeBtn);
        closeBtn.Width = 34;
        closeBtn.Height = 32;
        closeBtn.Click += (_, _) => Close();
        headRight.Children.Add(closeBtn);

        Grid.SetColumn(headRight, 1);
        head.Children.Add(headRight);
        root.Children.Add(head);

        // One-time pairing card (hidden once paired unless toggled)
        _pairCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2F, 0x3D)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var pairStack = new StackPanel();
        pairStack.Children.Add(new TextBlock
        {
            Text = "Однократная привязка устройства",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        pairStack.Children.Add(new TextBlock
        {
            Text = "Откройте LuminaMobile один раз в Wi-Fi (привяжется само) или введите код из настроек телефона:",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var codeRow = new Grid();
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _codeInput = new TextBox
        {
            Text = _remote.Config.FinderAccessCode,
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)),
            Foreground = Styles.BrushText,
            CaretBrush = Styles.BrushText,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x35, 0x45)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            FontFamily = Styles.MainFont,
            FontSize = 12.5
        };
        codeRow.Children.Add(_codeInput);

        var saveCodeBtn = new Button
        {
            Content = "Привязать",
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(saveCodeBtn);
        saveCodeBtn.Background = Styles.BrushAccent;
        saveCodeBtn.BorderBrush = Styles.BrushAccent;
        saveCodeBtn.Foreground = Brushes.White;
        saveCodeBtn.Padding = new Thickness(14, 7, 14, 7);
        saveCodeBtn.Click += async (_, _) =>
        {
            string clean = _codeInput.Text.Trim();
            if (clean.Length < 4)
            {
                _toastLabel.Text = "Код должен содержать от 4 символов";
                return;
            }
            _remote.Finder.SaveAccessCode(clean);
            _showPairEditor = false;
            SyncPairVisibility();
            await RefreshCloudStatusAsync();
        };
        Grid.SetColumn(saveCodeBtn, 1);
        codeRow.Children.Add(saveCodeBtn);
        pairStack.Children.Add(codeRow);
        _pairCard.Child = pairStack;
        root.Children.Add(_pairCard);

        // Main device console
        _consolePanel = new StackPanel();

        // Device summary card
        var deviceCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2F, 0x3D)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var devGrid = new Grid();
        devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        devGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _deviceDot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = Styles.BrushTextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        devGrid.Children.Add(_deviceDot);

        var devInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _deviceNameLabel = new TextBlock
        {
            Text = "Привязанный телефон",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _deviceMetaLabel = new TextBlock
        {
            Text = "Проверка соединения...",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        devInfo.Children.Add(_deviceNameLabel);
        devInfo.Children.Add(_deviceMetaLabel);
        Grid.SetColumn(devInfo, 1);
        devGrid.Children.Add(devInfo);

        var battPill = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x20, 0x26, 0x32)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x38, 0x48)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(99),
            Padding = new Thickness(9, 4, 9, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        _batteryBadge = new TextBlock
        {
            Text = "—%",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        battPill.Child = _batteryBadge;
        Grid.SetColumn(battPill, 2);
        devGrid.Children.Add(battPill);

        deviceCard.Child = devGrid;
        _consolePanel.Children.Add(deviceCard);

        // Primary actions
        _ringBtn = new Button
        {
            Content = "Сирена + вспышка",
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_ringBtn);
        _ringBtn.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        _ringBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        _ringBtn.Foreground = Brushes.White;
        _ringBtn.FontSize = 12.5;
        _ringBtn.Padding = new Thickness(12, 11, 12, 11);
        _ringBtn.Click += async (_, _) => await DispatchAsync("ring_start");
        _consolePanel.Children.Add(_ringBtn);

        _stopBtn = new Button
        {
            Content = "Выключить сирену",
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_stopBtn);
        _stopBtn.Background = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        _stopBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        _stopBtn.Foreground = Brushes.White;
        _stopBtn.FontSize = 12.5;
        _stopBtn.Padding = new Thickness(12, 11, 12, 11);
        _stopBtn.Click += async (_, _) => await DispatchAsync("ring_stop");
        _consolePanel.Children.Add(_stopBtn);

        var secRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var locateBtn = new Button
        {
            Content = "Найти на карте (GPS)",
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(locateBtn);
        locateBtn.Background = Styles.BrushAccent;
        locateBtn.BorderBrush = Styles.BrushAccent;
        locateBtn.Foreground = Brushes.White;
        locateBtn.Padding = new Thickness(10, 9, 10, 9);
        locateBtn.Click += async (_, _) => await DispatchAsync("locate");
        secRow.Children.Add(locateBtn);

        var webBtn = new Button
        {
            Content = "Веб-пульт (фото/звук)",
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(webBtn);
        webBtn.Padding = new Thickness(8, 9, 8, 9);
        webBtn.Click += (_, _) => OpenUrl(_remote.Finder.GetEffectiveFinderUrl());
        Grid.SetColumn(webBtn, 1);
        secRow.Children.Add(webBtn);
        _consolePanel.Children.Add(secRow);

        var mediaRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        mediaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mediaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _streamAudioBtn = new Button
        {
            Content = "Поток аудио (15с)",
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_streamAudioBtn);
        _streamAudioBtn.Padding = new Thickness(8, 8, 8, 8);
        _streamAudioBtn.Click += async (_, _) =>
        {
            string cmd = _audioStreaming ? "audio_stream_stop" : "audio_stream_start";
            await DispatchAsync(cmd, 15);
        };
        mediaRow.Children.Add(_streamAudioBtn);

        _archiveBtn = new Button
        {
            Content = "Архив (0)",
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_archiveBtn);
        _archiveBtn.Padding = new Thickness(8, 8, 8, 8);
        _archiveBtn.Click += (_, _) =>
        {
            string dir = FinderArchiveStore.GetRoomFolder(_remote.Config.FinderRoomKey);
            OpenUrl(dir);
        };
        Grid.SetColumn(_archiveBtn, 1);
        mediaRow.Children.Add(_archiveBtn);
        _consolePanel.Children.Add(mediaRow);

        // Location card
        var locCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2F, 0x3D)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 12)
        };
        var locStack = new StackPanel();
        _locLabel = new TextBlock
        {
            Text = "Координаты ещё не запрашивались",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        locStack.Children.Add(_locLabel);

        _openMapBtn = new Button
        {
            Content = "Открыть на Google Картах",
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 8, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_openMapBtn);
        _openMapBtn.Padding = new Thickness(10, 7, 10, 7);
        _openMapBtn.Click += (_, _) =>
        {
            if (_hasCoords)
            {
                string lat = _lastLat.ToString("F6", CultureInfo.InvariantCulture);
                string lng = _lastLng.ToString("F6", CultureInfo.InvariantCulture);
                OpenUrl($"https://maps.google.com/?q={lat},{lng}");
            }
        };
        locStack.Children.Add(_openMapBtn);
        locCard.Child = locStack;
        _consolePanel.Children.Add(locCard);

        // Lock-screen message card
        var msgCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2F, 0x3D)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 12),
            Margin = new Thickness(0, 10, 0, 0)
        };
        var msgStack = new StackPanel();
        var msgHead = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        msgHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        msgHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        msgHead.Children.Add(new TextBlock
        {
            Text = "Сообщение на экран блокировки",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        });
        _msgStateLabel = new TextBlock
        {
            Text = "Скрыто",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11
        };
        Grid.SetColumn(_msgStateLabel, 1);
        msgHead.Children.Add(_msgStateLabel);
        msgStack.Children.Add(msgHead);

        _msgInput = new TextBox
        {
            Text = "Телефон потерян. Пожалуйста, позвоните владельцу.",
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)),
            Foreground = Styles.BrushText,
            CaretBrush = Styles.BrushText,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x35, 0x45)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
            Margin = new Thickness(0, 0, 0, 6)
        };
        msgStack.Children.Add(_msgInput);

        _phoneInput = new TextBox
        {
            Text = "",
            ToolTip = "Контактный номер (необязательно)",
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)),
            Foreground = Styles.BrushText,
            CaretBrush = Styles.BrushText,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x35, 0x45)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 8)
        };
        msgStack.Children.Add(_phoneInput);

        var msgBtnRow = new Grid();
        msgBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        msgBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sendMsgBtn = new Button
        {
            Content = "Показать на экране",
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(sendMsgBtn);
        sendMsgBtn.Background = Styles.BrushAccent;
        sendMsgBtn.BorderBrush = Styles.BrushAccent;
        sendMsgBtn.Foreground = Brushes.White;
        sendMsgBtn.Padding = new Thickness(10, 7, 10, 7);
        sendMsgBtn.Click += async (_, _) =>
        {
            string txt = _msgInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(txt))
            {
                _toastLabel.Text = "Введите текст сообщения";
                return;
            }
            await DispatchAsync("lock_message", 5, txt, _phoneInput.Text.Trim());
        };
        msgBtnRow.Children.Add(sendMsgBtn);

        _clearMsgBtn = new Button
        {
            Content = "Убрать",
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_clearMsgBtn);
        _clearMsgBtn.Padding = new Thickness(12, 7, 12, 7);
        _clearMsgBtn.Click += async (_, _) => await DispatchAsync("lock_message_clear");
        Grid.SetColumn(_clearMsgBtn, 1);
        msgBtnRow.Children.Add(_clearMsgBtn);

        msgStack.Children.Add(msgBtnRow);

        _replyLabel = new TextBlock
        {
            Text = "",
            Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC)),
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        msgStack.Children.Add(_replyLabel);

        msgCard.Child = msgStack;
        _consolePanel.Children.Add(msgCard);

        _toastLabel = new TextBlock
        {
            Text = "",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 2, 0)
        };
        _consolePanel.Children.Add(_toastLabel);

        root.Children.Add(_consolePanel);
        Content = frame;
    }

    private void SyncPairVisibility()
    {
        bool hasRoom = !string.IsNullOrWhiteSpace(_remote.Config.FinderRoomKey);
        _pairCard.Visibility = _showPairEditor || !hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _consolePanel.Visibility = hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _togglePairBtn.Visibility = hasRoom ? Visibility.Visible : Visibility.Collapsed;
        _togglePairBtn.Content = _showPairEditor ? "Скрыть" : "Сменить код";
    }

    private async Task DispatchAsync(string cmd, int durationSec = 5, string? message = null, string? phone = null)
    {
        _toastLabel.Text = "Отправка команды...";
        var (localSent, cloudSent, err) = await _remote.Finder.SendCommandAsync(cmd, durationSec, message, phone);
        if (localSent || cloudSent)
        {
            var via = localSent && cloudSent ? "Wi-Fi + Облако" : (localSent ? "Wi-Fi" : "Облако");
            _toastLabel.Text = $"Команда выполнена через {via}.";
        }
        else
        {
            _toastLabel.Text = $"Ошибка: {err}";
        }
        await Task.Delay(700);
        await RefreshCloudStatusAsync();
    }

    private async Task RefreshCloudStatusAsync()
    {
        SyncPairVisibility();
        var st = await _remote.Finder.FetchCloudStatusAsync();
        if (!st.HasRoom)
        {
            _deviceNameLabel.Text = "Телефон не привязан";
            _deviceMetaLabel.Text = st.LastError;
            _deviceDot.Fill = Styles.BrushTextMuted;
            return;
        }

        _deviceNameLabel.Text = st.DeviceName;
        _batteryBadge.Text = st.BatteryPct >= 0 ? $"{st.BatteryPct}%" : "—%";

        if (st.Ringing)
        {
            _deviceDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            _ringBtn.Visibility = Visibility.Collapsed;
            _stopBtn.Visibility = Visibility.Visible;
        }
        else
        {
            _deviceDot.Fill = st.Online
                ? new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E))
                : Styles.BrushTextMuted;
            _ringBtn.Visibility = Visibility.Visible;
            _stopBtn.Visibility = Visibility.Collapsed;
        }

        _audioStreaming = st.AudioStreaming;
        _streamAudioBtn.Content = st.AudioStreaming ? "Стоп поток" : "Поток аудио (15с)";
        _archiveBtn.Content = $"Архив ({st.ArchivedFilesCount})";

        string when = st.UpdatedAtMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(st.UpdatedAtMs).ToLocalTime().ToString("HH:mm:ss")
            : "нет отклика";
        string netLabel = st.Ringing ? "Сирена звучит" : (st.Online ? "В сети" : $"Обновлено в {when}");
        _deviceMetaLabel.Text = string.IsNullOrWhiteSpace(st.LastError)
            ? netLabel
            : $"{netLabel} · {st.LastError}";

        if (st.HasLocation)
        {
            _hasCoords = true;
            _lastLat = st.Lat;
            _lastLng = st.Lng;
            string prov = string.IsNullOrWhiteSpace(st.Provider) ? "" : $" · {st.Provider}";
            string locTime = st.LocationTimestampMs > 0
                ? $" · {DateTimeOffset.FromUnixTimeMilliseconds(st.LocationTimestampMs).ToLocalTime():HH:mm:ss}"
                : "";
            _locLabel.Text = $"GPS: {st.Lat:F6}, {st.Lng:F6} (±{Math.Round(st.AccuracyM)} м{prov}{locTime})";
            _locLabel.Foreground = Styles.BrushText;
            _openMapBtn.Visibility = Visibility.Visible;
        }

        _msgStateLabel.Text = st.LockMessageActive ? "На экране" : "Скрыто";
        _msgStateLabel.Foreground = st.LockMessageActive
            ? new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC))
            : Styles.BrushTextMuted;

        if (!string.IsNullOrWhiteSpace(st.ReplyText))
        {
            string rTime = st.ReplyTimestampMs > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(st.ReplyTimestampMs).ToLocalTime().ToString("HH:mm:ss")
                : "";
            _replyLabel.Text = string.IsNullOrEmpty(rTime)
                ? $"Ответ с телефона: {st.ReplyText}"
                : $"Ответ ({rTime}): {st.ReplyText}";
            _replyLabel.Visibility = Visibility.Visible;
        }
        else
        {
            _replyLabel.Visibility = Visibility.Collapsed;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
