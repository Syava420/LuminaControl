using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace LuminaControl.Remote;

/// <summary>
/// Компактное окно подтверждения при подключении телефона в домашней сети Wi-Fi без QR/ссылки.
/// </summary>
public sealed class PairApprovalWindow : Window
{
    private readonly TaskCompletionSource<(bool Approved, string Scope)> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DispatcherTimer _countdownTimer;
    private readonly Button _allowBtn;
    private readonly RadioButton _scopeFullRadio;
    private readonly RadioButton _scopeChatRadio;
    private int _secondsLeft = 55;
    private bool _resolved;

    private PairApprovalWindow(string clientDeviceName, string remoteIp, string requestedScope)
    {
        Title = "LuminaControl — Запрос доступа";
        Width = 376;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowActivated = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1D));

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12)
        });

        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/LuminaControl;component/app.ico", UriKind.RelativeOrAbsolute)); } catch { }

        var outer = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1D)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x38, 0x48)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 18)
        };
        outer.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Left) DragMove(); };

        var stack = new StackPanel();

        var headRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        headRow.Children.Add(new Ellipse
        {
            Width = 9, Height = 9,
            Fill = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        headRow.Children.Add(new TextBlock
        {
            Text = "Запрос на подключение (Wi-Fi)",
            FontFamily = Styles.MainFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Styles.BrushTextMuted
        });
        stack.Children.Add(headRow);

        string safeName = string.IsNullOrWhiteSpace(clientDeviceName) ? "Телефон" : clientDeviceName.Trim();
        stack.Children.Add(new TextBlock
        {
            Text = $"Подключить устройство «{safeName}»?",
            FontFamily = Styles.MainFont, FontSize = 15, FontWeight = FontWeights.Bold,
            Foreground = Styles.BrushText, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        });

        stack.Children.Add(new TextBlock
        {
            Text = $"Локальный адрес: {(string.IsNullOrWhiteSpace(remoteIp) ? "домашняя сеть" : remoteIp)}",
            FontFamily = Styles.MainFont, FontSize = 11.5, Foreground = Styles.BrushTextMuted,
            Margin = new Thickness(0, 0, 0, 12)
        });

        bool defaultChat = string.Equals(requestedScope, "chatOnly", StringComparison.OrdinalIgnoreCase);
        _scopeFullRadio = MakeScopeRadio("Полный доступ (пульт ПК, яркость, экран и файлы)", !defaultChat);
        _scopeChatRadio = MakeScopeRadio("Только чат и обмен файлами (без пульта ПК)", defaultChat);

        var scopeBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x19, 0x1E, 0x28)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x30, 0x3F)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 14),
            Child = new StackPanel { Children = { _scopeFullRadio, _scopeChatRadio } }
        };
        stack.Children.Add(scopeBox);

        var btns = new Grid();
        btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var denyBtn = new Button { Content = "Отклонить", Cursor = Cursors.Hand };
        Styles.StyleActionButton(denyBtn);
        denyBtn.Click += (_, _) => ResolveAndClose(false);
        Grid.SetColumn(denyBtn, 0);
        btns.Children.Add(denyBtn);

        _allowBtn = new Button
        {
            Content = $"Разрешить ({_secondsLeft})",
            Cursor = Cursors.Hand
        };
        Styles.StyleActionButton(_allowBtn);
        _allowBtn.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        _allowBtn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x52, 0x94, 0xFA));
        _allowBtn.Foreground = Brushes.White;
        _allowBtn.Click += (_, _) => ResolveAndClose(true);
        Grid.SetColumn(_allowBtn, 2);
        btns.Children.Add(_allowBtn);

        stack.Children.Add(btns);
        outer.Child = stack;
        Content = outer;

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) =>
        {
            _secondsLeft--;
            if (_secondsLeft <= 0)
            {
                ResolveAndClose(false);
            }
            else
            {
                _allowBtn.Content = $"Разрешить ({_secondsLeft})";
            }
        };
        Loaded += (_, _) =>
        {
            _countdownTimer.Start();
            Activate();
        };
        Closed += (_, _) =>
        {
            _countdownTimer.Stop();
            if (!_resolved)
            {
                _resolved = true;
                _tcs.TrySetResult((false, "full"));
            }
        };
    }

    private static RadioButton MakeScopeRadio(string label, bool isChecked) =>
        new()
        {
            Content = label,
            IsChecked = isChecked,
            GroupName = "PairScope",
            Foreground = Styles.BrushText,
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = Cursors.Hand
        };

    private void ResolveAndClose(bool approved)
    {
        if (_resolved) return;
        _resolved = true;
        _countdownTimer.Stop();
        string scope = _scopeChatRadio.IsChecked == true ? "chatOnly" : "full";
        _tcs.TrySetResult((approved, scope));
        Close();
    }

    public static Task<(bool Approved, string Scope)> RequestApprovalAsync(string clientDeviceName, string remoteIp, string requestedScope)
    {
        var app = Application.Current;
        if (app?.Dispatcher == null)
            return Task.FromResult((false, "full"));

        return app.Dispatcher.InvokeAsync(() =>
        {
            var win = new PairApprovalWindow(clientDeviceName, remoteIp, requestedScope);
            win.Show();
            return win._tcs.Task;
        }).Task.Unwrap();
    }
}
