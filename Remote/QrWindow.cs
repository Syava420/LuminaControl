using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using QRCoder;

namespace LuminaControl.Remote;

public sealed class QrWindow : Window
{
    private readonly RemoteManager _remote;

    private CheckBox _enabledSwitch = null!;
    private ComboBox _adapterBox = null!;
    private TextBox _urlBox = null!;
    private TextBlock _statusLabel = null!;
    private Ellipse _statusDot = null!;
    private Image _qrImage = null!;
    private Border _qrContainer = null!;
    private Button _copyBtn = null!;

    private List<NetworkAdapterOption> _adapters = [];
    private bool _suppressEvents;

    public QrWindow(RemoteManager remote)
    {
        _remote = remote;

        Title = "Пульт с телефона — LuminaControl";
        Width = 372;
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
        _remote.StateUpdated += OnRemoteStateUpdated;
        Closed += (_, _) => _remote.StateUpdated -= OnRemoteStateUpdated;

        RefreshView();
    }

    private void BuildUi()
    {
        var frame = new Border
        {
            Background = Styles.BrushBg,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(10),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 15,
                ShadowDepth = 2,
                Opacity = 0.55
            }
        };

        var root = new StackPanel();

        // Title bar
        var titleBar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x1C)),
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            Height = 42
        };
        titleBar.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        };

        var titleGrid = new Grid();
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        _statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = Styles.BrushAccent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        var titleLbl = new TextBlock
        {
            Text = "Пульт с телефона",
            FontFamily = Styles.MainFont,
            FontSize = 13,
            Foreground = Styles.BrushText,
            VerticalAlignment = VerticalAlignment.Center
        };

        titleStack.Children.Add(_statusDot);
        titleStack.Children.Add(titleLbl);
        titleGrid.Children.Add(titleStack);

        var closeBtn = new Button { Content = "✕" };
        Styles.StyleCloseButton(closeBtn);
        closeBtn.Click += (_, _) => Close();
        Grid.SetColumn(closeBtn, 1);
        titleGrid.Children.Add(closeBtn);

        titleBar.Child = titleGrid;
        root.Children.Add(titleBar);

        // Content
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };

        // Enable toggle row
        var toggleCard = new Border
        {
            Background = Styles.BrushCard,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var toggleGrid = new Grid();
        toggleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toggleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _enabledSwitch = new CheckBox
        {
            Content = "Включить локальный пульт (Wi-Fi)",
            FontFamily = Styles.MainFont,
            FontSize = 12,
            Foreground = Styles.BrushText
        };
        Styles.StyleCheckBoxAsSwitch(_enabledSwitch);
        _enabledSwitch.Checked += (_, _) => { if (!_suppressEvents) _remote.SetEnabled(true); };
        _enabledSwitch.Unchecked += (_, _) => { if (!_suppressEvents) _remote.SetEnabled(false); };
        toggleGrid.Children.Add(_enabledSwitch);

        _statusLabel = new TextBlock
        {
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Styles.BrushTextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };
        Grid.SetRow(_statusLabel, 1);
        toggleGrid.Children.Add(_statusLabel);

        toggleCard.Child = toggleGrid;
        body.Children.Add(toggleCard);

        // QR card
        _qrContainer = new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 12)
        };
        _qrImage = new Image
        {
            Width = 186,
            Height = 186,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(_qrImage, BitmapScalingMode.NearestNeighbor);
        _qrContainer.Child = _qrImage;
        body.Children.Add(_qrContainer);

        // Adapter row
        var adapterRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        adapterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        adapterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _adapterBox = new ComboBox
        {
            Height = 32,
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Brushes.Black,
            Background = Styles.BrushCard,
            BorderBrush = Styles.BrushBorder,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Styles.BrushCard));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Styles.BrushText));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        _adapterBox.ItemContainerStyle = itemStyle;
        _adapterBox.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_adapterBox.SelectedItem is NetworkAdapterOption opt)
            {
                _remote.SetPreferredAdapter(opt.Id);
            }
        };
        adapterRow.Children.Add(_adapterBox);

        var refreshNetBtn = new Button { Content = "Сеть" };
        Styles.StyleActionButton(refreshNetBtn);
        refreshNetBtn.Padding = new Thickness(10, 6, 10, 6);
        refreshNetBtn.Click += (_, _) => RefreshView();
        Grid.SetColumn(refreshNetBtn, 1);
        adapterRow.Children.Add(refreshNetBtn);
        body.Children.Add(adapterRow);

        // URL row
        _urlBox = new TextBox
        {
            IsReadOnly = true,
            Height = 32,
            Background = Styles.BrushCard,
            Foreground = Styles.BrushText,
            BorderBrush = Styles.BrushBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        body.Children.Add(_urlBox);

        // Action buttons
        var actionGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        actionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _copyBtn = new Button { Content = "Копировать ссылку" };
        Styles.StyleActionButton(_copyBtn);
        _copyBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_urlBox.Text)) return;
            try
            {
                Clipboard.SetText(_urlBox.Text);
                _copyBtn.Content = "Скопировано ✓";
            }
            catch { }
        };
        actionGrid.Children.Add(_copyBtn);

        var rotateBtn = new Button { Content = "Новый токен" };
        Styles.StyleActionButton(rotateBtn);
        rotateBtn.Click += (_, _) =>
        {
            _remote.RotateToken();
            _copyBtn.Content = "Копировать ссылку";
        };
        Grid.SetColumn(rotateBtn, 2);
        actionGrid.Children.Add(rotateBtn);

        body.Children.Add(actionGrid);

        var hint = new TextBlock
        {
            Text = "Наведи камеру телефона (в том же Wi-Fi) на QR-код и добавь страницу на главный экран. При первом запуске разреши доступ в брандмауэре Windows. В окнах от имени администратора (например, Диспетчер задач) ввод может блокироваться системой Windows.",
            FontFamily = Styles.MainFont,
            FontSize = 11,
            Foreground = Styles.BrushTextMuted,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16
        };
        body.Children.Add(hint);

        root.Children.Add(body);
        frame.Child = root;
        Content = frame;
    }

    private void OnRemoteStateUpdated()
    {
        Dispatcher.InvokeAsync(RefreshView);
    }

    private void RefreshView()
    {
        _suppressEvents = true;
        try
        {
            _enabledSwitch.IsChecked = _remote.Config.Enabled;
            _adapters = RemoteSettings.GetLanAdapters();
            _adapterBox.ItemsSource = _adapters;
            _adapterBox.DisplayMemberPath = nameof(NetworkAdapterOption.DisplayLabel);

            var selected = RemoteSettings.ResolvePreferredAdapter(_remote.Config, _adapters);
            _adapterBox.SelectedItem = selected;

            if (!_remote.Config.Enabled)
            {
                _statusDot.Fill = Styles.BrushTextMuted;
                _statusLabel.Text = "Пульт выключен.";
                _qrContainer.Opacity = 0.35;
                _urlBox.Text = string.Empty;
                _qrImage.Source = null;
                return;
            }

            if (!string.IsNullOrEmpty(_remote.Server.LastError))
            {
                _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                _statusLabel.Text = _remote.Server.LastError;
                _qrContainer.Opacity = 0.35;
                _urlBox.Text = string.Empty;
                return;
            }

            if (selected == null)
            {
                _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
                _statusLabel.Text = $"Сервер запущен (порт {_remote.Server.ActualPort}), но локальная Wi-Fi/LAN сеть не найдена.";
                _qrContainer.Opacity = 0.35;
                _urlBox.Text = string.Empty;
                _qrImage.Source = null;
                return;
            }

            _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            int clients = _remote.Server.ConnectedClientCount;
            _statusLabel.Text = clients > 0
                ? $"Активен · порт {_remote.Server.ActualPort} · подключено: {clients}"
                : $"Активен · порт {_remote.Server.ActualPort} · ждёт телефон";

            string url = _remote.BuildConnectionUrl(selected.IpAddress);
            _urlBox.Text = url;
            _qrContainer.Opacity = 1.0;
            _qrImage.Source = RenderQrBitmap(url);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private static BitmapSource RenderQrBitmap(string content)
    {
        using var gen = new QRCodeGenerator();
        using QRCodeData data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        int size = data.ModuleMatrix.Count;
        const int scale = 6;
        int pxSize = size * scale;

        byte[] pixels = new byte[pxSize * pxSize];
        for (int y = 0; y < size; y++)
        {
            var row = data.ModuleMatrix[y];
            for (int x = 0; x < size; x++)
            {
                byte color = row[x] ? (byte)0x12 : (byte)0xFF;
                for (int sy = 0; sy < scale; sy++)
                {
                    int rowOffset = (y * scale + sy) * pxSize + x * scale;
                    for (int sx = 0; sx < scale; sx++)
                    {
                        pixels[rowOffset + sx] = color;
                    }
                }
            }
        }

        var bmp = BitmapSource.Create(
            pxSize,
            pxSize,
            96,
            96,
            PixelFormats.Gray8,
            null,
            pixels,
            pxSize
        );
        bmp.Freeze();
        return bmp;
    }
}
