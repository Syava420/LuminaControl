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
using System.Windows.Threading;

namespace LuminaControl.Remote;

/// <summary>
/// Compact dark WPF dialog to ring, stop, locate, or open the web console for the lost phone.
/// </summary>
public sealed class FinderWindow : Window
{
    private readonly RemoteManager _remote;
    private readonly DispatcherTimer _pollTimer;

    private TextBox _codeInput = null!;
    private TextBlock _statusLabel = null!;
    private TextBlock _locLabel = null!;
    private Button _ringBtn = null!;
    private Button _stopBtn = null!;
    private Button _openMapBtn = null!;
    private double _lastLat;
    private double _lastLng;
    private bool _hasCoords;

    public FinderWindow(RemoteManager remote)
    {
        _remote = remote;
        Title = "Найти телефон — LuminaControl";
        Width = 390;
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

        BuildUi();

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
            Background = Styles.BrushBg,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(10),
            Padding = new Thickness(18, 16, 18, 18),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.55
            }
        };

        var root = new StackPanel();
        frame.Child = root;

        // Header
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        };

        head.Children.Add(new TextBlock
        {
            Text = "Поиск телефона",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var closeBtn = new Button
        {
            Content = "✕",
            Width = 28,
            Height = 28,
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(closeBtn);
        closeBtn.Click += (_, _) => Close();
        Grid.SetColumn(closeBtn, 1);
        head.Children.Add(closeBtn);
        root.Children.Add(head);

        // Status
        _statusLabel = new TextBlock
        {
            Text = "Проверка состояния...",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(_statusLabel);

        // Access code row
        var codeRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _codeInput = new TextBox
        {
            Text = _remote.Config.FinderAccessCode,
            Background = Styles.BrushCard,
            Foreground = Styles.BrushText,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            FontFamily = Styles.MainFont,
            FontSize = 12,
            ToolTip = "Код доступа из настроек LuminaMobile"
        };
        codeRow.Children.Add(_codeInput);

        var saveCodeBtn = new Button
        {
            Content = "Код",
            Margin = new Thickness(6, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(saveCodeBtn);
        saveCodeBtn.Padding = new Thickness(10, 6, 10, 6);
        saveCodeBtn.Click += async (_, _) =>
        {
            _remote.Finder.SaveAccessCode(_codeInput.Text);
            await RefreshCloudStatusAsync();
        };
        Grid.SetColumn(saveCodeBtn, 1);
        codeRow.Children.Add(saveCodeBtn);
        root.Children.Add(codeRow);

        // Primary actions
        var btnRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _ringBtn = new Button
        {
            Content = "Сирена + вспышка",
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_ringBtn);
        _ringBtn.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        _ringBtn.Foreground = Brushes.White;
        _ringBtn.Padding = new Thickness(10, 9, 10, 9);
        _ringBtn.Click += async (_, _) => await DispatchAsync("ring_start");
        btnRow.Children.Add(_ringBtn);

        _stopBtn = new Button
        {
            Content = "Стоп сирены",
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_stopBtn);
        _stopBtn.Padding = new Thickness(10, 9, 10, 9);
        _stopBtn.Click += async (_, _) => await DispatchAsync("ring_stop");
        Grid.SetColumn(_stopBtn, 1);
        btnRow.Children.Add(_stopBtn);
        root.Children.Add(btnRow);

        var secRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var locateBtn = new Button
        {
            Content = "Координаты GPS",
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(locateBtn);
        locateBtn.Padding = new Thickness(10, 8, 10, 8);
        locateBtn.Click += async (_, _) => await DispatchAsync("locate");
        secRow.Children.Add(locateBtn);

        var webBtn = new Button
        {
            Content = "Веб-пульт (фото/аудио)",
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(webBtn);
        webBtn.Padding = new Thickness(8, 8, 8, 8);
        webBtn.Click += (_, _) => OpenUrl(_remote.Finder.GetEffectiveFinderUrl());
        Grid.SetColumn(webBtn, 1);
        secRow.Children.Add(webBtn);
        root.Children.Add(secRow);

        // Location output
        _locLabel = new TextBlock
        {
            Text = "Координаты ещё не запрашивались",
            Foreground = Styles.BrushTextMuted,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        root.Children.Add(_locLabel);

        _openMapBtn = new Button
        {
            Content = "Открыть на Google Картах",
            Visibility = Visibility.Collapsed,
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
        root.Children.Add(_openMapBtn);

        Content = frame;
    }

    private async Task DispatchAsync(string cmd)
    {
        _statusLabel.Text = $"Отправка команды «{cmd}»...";
        var (localSent, cloudSent, err) = await _remote.Finder.SendCommandAsync(cmd);
        if (localSent || cloudSent)
        {
            var via = localSent && cloudSent ? "Wi-Fi + Firebase" : (localSent ? "Wi-Fi" : "Firebase");
            _statusLabel.Text = $"Команда «{cmd}» отправлена ({via}).";
        }
        else
        {
            _statusLabel.Text = $"Ошибка: {err}";
        }
        await Task.Delay(700);
        await RefreshCloudStatusAsync();
    }

    private async Task RefreshCloudStatusAsync()
    {
        var st = await _remote.Finder.FetchCloudStatusAsync();
        if (!st.HasRoom)
        {
            _statusLabel.Text = st.LastError;
            return;
        }
        string batt = st.BatteryPct >= 0 ? $" · 🔋 {st.BatteryPct}%" : "";
        string state = st.Ringing ? "Сирена звучит!" : "Готов";
        string err = string.IsNullOrWhiteSpace(st.LastError) ? "" : $"\n{st.LastError}";
        _statusLabel.Text = $"{st.DeviceName}{batt} · {state}{err}";

        if (st.HasLocation)
        {
            _hasCoords = true;
            _lastLat = st.Lat;
            _lastLng = st.Lng;
            _locLabel.Text = $"GPS: {st.Lat:F6}, {st.Lng:F6} (±{Math.Round(st.AccuracyM)} м)";
            _openMapBtn.Visibility = Visibility.Visible;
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
