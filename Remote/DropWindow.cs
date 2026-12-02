using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using LuminaControl.Remote.Rgb;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LuminaControl.Remote;

public sealed class DropWindow : Window
{
    private readonly RemoteManager _remote;
    private readonly Action? _onOpenFinder;
    private WebView2? _webView;
    private Grid _contentHost = null!;
    private TextBlock _statusText = null!;
    private Ellipse _statusDot = null!;
    private Window? _qrPopup;
    private Window? _dropCatcher;
    private DispatcherTimer? _dropGuardTimer;
    private bool _webInitStarted;
    private bool _wendyUiVisible;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    public DropWindow(RemoteManager remote, Action? onOpenFinder = null)
    {
        _remote = remote;
        _onOpenFinder = onOpenFinder;

        Title = "LuminaDrop — Чат";
        Width = 460;
        Height = 700;
        MinWidth = 360;
        MinHeight = 520;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.CanResize;
        Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(10)
        });

        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/LuminaControl;component/app.ico", UriKind.RelativeOrAbsolute)); } catch { }

        BuildUi();

        PreviewKeyDown += OnWindowPreviewKeyDown;
        DragEnter += OnWindowDragEnter;
        DragOver += OnWindowDragOver;
        Drop += OnWindowDrop;
        Loaded += (_, _) => _ = InitializeWebChatAsync();
        Closed += (_, _) =>
        {
            try { _dropCatcher?.Close(); } catch { }
            try { _qrPopup?.Close(); } catch { }
            try { _webView?.Dispose(); } catch { }
        };
    }

    private string BuildLocalChatUrl()
    {
        if (!_remote.Server.IsRunning)
            _remote.SetEnabled(true);

        int port = _remote.Server.ActualPort > 0 ? _remote.Server.ActualPort : _remote.Config.Port;
        return $"http://127.0.0.1:{port}/?token={Uri.EscapeDataString(_remote.Config.ChatToken)}&device={Uri.EscapeDataString("ПК")}&embed=pc";
    }

    private void BuildUi()
    {
        var frame = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x27, 0x2E, 0x3B)),
            BorderThickness = new Thickness(1)
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x15, 0x1B, 0x24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x29, 0x36)),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        titleBar.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Left) DragMove(); };

        var titleGrid = new Grid();
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var peerStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _statusDot = new Ellipse
        {
            Width = 8, Height = 8,
            Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        peerStack.Children.Add(_statusDot);

        var titleMeta = new StackPanel();
        titleMeta.Children.Add(new TextBlock
        {
            Text = "LuminaDrop",
            FontFamily = Styles.MainFont, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Styles.BrushText
        });
        _statusText = new TextBlock
        {
            Text = "Telegram-чат · файлы и ссылки",
            FontFamily = Styles.MainFont, FontSize = 10.5, Foreground = Styles.BrushTextMuted
        };
        titleMeta.Children.Add(_statusText);
        peerStack.Children.Add(titleMeta);
        titleGrid.Children.Add(peerStack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
        actions.Children.Add(MakeCaptionFolderButton(() => _remote.Drop.OpenDropFolder()));

        if (_onOpenFinder != null)
        {
            var findBtn = CreateCaptionButton("Найти");
            findBtn.ToolTip = "Найти телефон (сирена, GPS, веб-пульт)";
            findBtn.Click += (_, _) => _onOpenFinder();
            actions.Children.Add(findBtn);
        }

        var wendyBtn = CreateCaptionButton("WendyDrop"); // WendyDrop bridge
        wendyBtn.ToolTip = "Подключиться к WendyDrop";
        wendyBtn.Click += (_, _) => _ = _webView?.CoreWebView2?.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('wendy-open-panel'))");
        actions.Children.Add(wendyBtn);

        var moreBtn = MakeCaptionDotsButton();
        moreBtn.ToolTip = "Меню чата";
        moreBtn.ContextMenu = BuildMoreContextMenu();
        moreBtn.Click += (_, _) =>
        {
            if (moreBtn.ContextMenu != null)
            {
                moreBtn.ContextMenu.PlacementTarget = moreBtn;
                moreBtn.ContextMenu.IsOpen = true;
            }
        };
        actions.Children.Add(moreBtn);

        var closeBtn = new Button { Content = "✕", ToolTip = "Свернуть" };
        Styles.StyleCloseButton(closeBtn);
        closeBtn.Height = 43;
        closeBtn.Width = 44;
        closeBtn.Click += (_, _) => Hide();
        actions.Children.Add(closeBtn);

        Grid.SetColumn(actions, 1);
        titleGrid.Children.Add(actions);
        titleBar.Child = titleGrid;
        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);

        _contentHost = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)) };
        _webView = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x0E, 0x11, 0x17)
        };
        _contentHost.Children.Add(_webView);

        Grid.SetRow(_contentHost, 1);
        root.Children.Add(_contentHost);

        frame.Child = root;
        Content = frame;
    }

    private async Task InitializeWebChatAsync()
    {
        if (_webInitStarted || _webView == null) return;
        _webInitStarted = true;

        try
        {
            string userDataDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LuminaControl",
                "WebView2");
            Directory.CreateDirectory(userDataDir);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.WebMessageReceived += (_, args) =>
            {
                string msg = args.TryGetWebMessageAsString();
                if (msg == "wendy-drag-enter")
                {
                    _wendyUiVisible = true;
                    Dispatcher.BeginInvoke(ShowDropCatcher);
                }
                else if (msg == "lumina-drag-enter")
                {
                    _wendyUiVisible = false;
                    Dispatcher.BeginInvoke(ShowDropCatcher);
                }
                else if (msg == "wendy-room-open")
                {
                    _wendyUiVisible = true;
                }
                else if (msg == "wendy-room-close")
                {
                    _wendyUiVisible = false;
                }
            };
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = true;

            core.NavigationStarting += (_, args) =>
            {
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? u) &&
                    !u.IsLoopback &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    args.Cancel = true;
                    OpenExternalUrl(args.Uri);
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Uri))
                {
                    args.Handled = true;
                    OpenExternalUrl(args.Uri);
                }
            };

            _webView.Source = new Uri(BuildLocalChatUrl());
            _statusText.Text = "онлайн · синхронизировано";
        }
        catch (Exception ex)
        {
            Logger.Log($"DropWindow WebView2 init failed: {ex.Message}");
            _statusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            _statusText.Text = "WebView2 недоступен — открой в браузере";
            ShowBrowserFallback();
        }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private void ShowBrowserFallback()
    {
        _contentHost.Children.Clear();
        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(24)
        };
        stack.Children.Add(new TextBlock
        {
            Text = "Встроенный движок WebView2 не запустился. Открой Telegram-чат прямо в браузере ПК.",
            FontFamily = Styles.MainFont, FontSize = 13, Foreground = Styles.BrushText,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14), MaxWidth = 300
        });
        var openBtn = new Button { Content = "Открыть чат в браузере", Cursor = Cursors.Hand };
        Styles.StyleActionButton(openBtn);
        openBtn.Padding = new Thickness(16, 9, 16, 9);
        openBtn.Click += (_, _) => BrowserLauncher.OpenWebUi(BuildLocalChatUrl());
        stack.Children.Add(openBtn);
        _contentHost.Children.Add(stack);
    }

    private static Button CreateCaptionButton(object content, double width = double.NaN)
    {
        var btn = new Button
        {
            Content = content,
            Height = 43,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Foreground = Styles.BrushTextMuted,
            BorderThickness = new Thickness(0),
            Focusable = false
        };
        if (!double.IsNaN(width)) btn.Width = width;
        else btn.Padding = new Thickness(9, 0, 9, 0);

        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        btn.Template = template;

        btn.MouseEnter += (_, _) =>
        {
            btn.Background = new SolidColorBrush(Color.FromRgb(0x23, 0x2A, 0x36));
            btn.Foreground = Styles.BrushText;
        };
        btn.MouseLeave += (_, _) =>
        {
            btn.Background = Brushes.Transparent;
            btn.Foreground = Styles.BrushTextMuted;
        };
        return btn;
    }

    private static Button MakeCaptionFolderButton(Action onClick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M2,5 C2,3.9 2.9,3 4,3 H8.2 L10,5 H16 C17.1,5 18,5.9 18,7 V14 C18,15.1 17.1,16 16,16 H4 C2.9,16 2,15.1 2,14 Z"),
            Width = 14,
            Height = 14,
            Stretch = Stretch.Uniform,
            Stroke = Styles.BrushTextMuted,
            StrokeThickness = 1.6,
            Fill = Brushes.Transparent,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock
        {
            Text = "Папка",
            FontFamily = Styles.MainFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);
        row.Children.Add(label);

        var btn = CreateCaptionButton(row);
        btn.ToolTip = "Открыть папку LuminaDrop";
        btn.MouseEnter += (_, _) => icon.Stroke = Styles.BrushText;
        btn.MouseLeave += (_, _) => icon.Stroke = Styles.BrushTextMuted;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button MakeCaptionDotsButton()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            stack.Children.Add(new Ellipse
            {
                Width = 3.2,
                Height = 3.2,
                Fill = Styles.BrushTextMuted,
                Margin = new Thickness(0, i == 0 ? 0 : 2.5, 0, 0)
            });
        }
        var btn = CreateCaptionButton(stack, width: 40);
        btn.MouseEnter += (_, _) =>
        {
            foreach (Ellipse dot in stack.Children) dot.Fill = Styles.BrushText;
        };
        btn.MouseLeave += (_, _) =>
        {
            foreach (Ellipse dot in stack.Children) dot.Fill = Styles.BrushTextMuted;
        };
        return btn;
    }

    private ContextMenu BuildMoreContextMenu()
    {
        var menu = new ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x22, 0x2E)),
            Foreground = Styles.BrushText,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x36, 0x46)),
            BorderThickness = new Thickness(1),
            HasDropShadow = true
        };
        var menuTpl = new ControlTemplate(typeof(ContextMenu));
        var menuBorder = new FrameworkElementFactory(typeof(Border));
        menuBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(ContextMenu.BackgroundProperty));
        menuBorder.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(ContextMenu.BorderBrushProperty));
        menuBorder.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(ContextMenu.BorderThicknessProperty));
        menuBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        menuBorder.SetValue(Border.PaddingProperty, new Thickness(4));
        var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));
        menuBorder.AppendChild(itemsPresenter);
        menuTpl.VisualTree = menuBorder;
        menu.Template = menuTpl;

        MenuItem MakeItem(string header, Action action)
        {
            var item = new MenuItem
            {
                Header = header,
                Foreground = Styles.BrushText,
                Background = Brushes.Transparent,
                Padding = new Thickness(12, 7, 14, 7),
                FontFamily = Styles.MainFont,
                FontSize = 12.5
            };
            var tpl = new ControlTemplate(typeof(MenuItem));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(MenuItem.BackgroundProperty));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(MenuItem.PaddingProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x28, 0x32, 0x44)), "Bd"));
            tpl.Triggers.Add(hover);
            item.Template = tpl;
            item.Click += (_, _) => action();
            return item;
        }

        if (_onOpenFinder != null)
        {
            menu.Items.Add(MakeItem("Найти телефон", _onOpenFinder));
        }
        menu.Items.Add(MakeItem("WendyDrop (к другу)", () => _ = _webView?.CoreWebView2?.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('wendy-open-panel'))"))); // WendyDrop bridge
        menu.Items.Add(MakeItem("QR чат (гостевой)", OpenGuestQrPopup));
        menu.Items.Add(MakeItem("Открыть в браузере", () => BrowserLauncher.OpenWebUi(BuildLocalChatUrl())));
        var sep = new Separator
        {
            Margin = new Thickness(6, 4, 6, 4),
            Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x36, 0x46)),
            Height = 1
        };
        menu.Items.Add(sep);
        menu.Items.Add(MakeItem("Очистить переписку", () =>
        {
            _remote.Drop.ClearItems();
            _statusText.Text = "Переписка очищена";
        }));
        return menu;
    }

    private void OpenGuestQrPopup()
    {
        var adapters = RemoteSettings.GetLanAdapters();
        var selected = RemoteSettings.ResolvePreferredAdapter(_remote.Config, adapters);
        if (selected == null)
        {
            _statusText.Text = "Локальная Wi-Fi сеть не найдена";
            return;
        }

        string chatUrl = _remote.BuildChatUrl(selected.IpAddress);
        try { _qrPopup?.Close(); } catch { }

        var w = new Window
        {
            Title = "QR для чата (гостевой доступ)",
            Width = 310,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.ToolWindow,
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1D)),
            Foreground = Styles.BrushText,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = "Вход только в чат и файлы (без пульта ПК)",
            FontFamily = Styles.MainFont, FontSize = 12, Foreground = Styles.BrushText,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        panel.Children.Add(new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(10), Padding = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image { Source = QrSvgHelper.RenderWpfBitmap(chatUrl, 6), Width = 200, Height = 200 }
        });
        panel.Children.Add(new TextBox
        {
            Text = chatUrl, IsReadOnly = true, Margin = new Thickness(0, 10, 0, 8),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x1C, 0x24)), Foreground = Styles.BrushTextMuted,
            BorderBrush = Styles.BrushBorder, Padding = new Thickness(8, 5, 8, 5), FontSize = 10.5
        });
        var copyBtn = new Button { Content = "Копировать гостевую ссылку", Cursor = Cursors.Hand };
        Styles.StyleActionButton(copyBtn);
        copyBtn.Click += (_, _) =>
        {
            try { Clipboard.SetText(chatUrl); copyBtn.Content = "Скопировано ✓"; } catch { }
        };
        panel.Children.Add(copyBtn);

        w.Content = panel;
        _qrPopup = w;
        w.Show();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var paths = Clipboard.GetFileDropList().Cast<string>().Where(File.Exists).ToList();
                    if (paths.Count > 0)
                    {
                        if (_remote.Server.IsWendyRoomActive) // WendyDrop bridge
                        {
                            _ = _remote.Server.WendyBridge.UploadLocalFilesAsync(paths);
                            _statusText.Text = $"Отправка в WendyDrop: {paths.Count}";
                        }
                        else
                        {
                            int added = _remote.Drop.AddPcFiles(paths);
                            _statusText.Text = $"Вставлено файлов: {added}";
                        }
                        e.Handled = true;
                    }
                }
            }
            catch { }
        }
        else if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDropCatcher();
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            string[] captured = files.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (_wendyUiVisible && _remote.Server.IsWendyRoomActive) // WendyDrop bridge
            {
                if (captured.Length > 0)
                {
                    _ = Task.Run(() => _remote.Server.WendyBridge.UploadLocalFilesAsync(captured));
                    _statusText.Text = $"Отправка в WendyDrop: {captured.Length}";
                }
                else
                {
                    _statusText.Text = "Выберите файлы или папку";
                }
            }
            else
            {
                if (captured.Length > 0)
                {
                    _statusText.Text = $"Подготовка для LuminaDrop: {captured.Length}";
                    _ = Task.Run(async () =>
                    {
                        int count = await _remote.Drop.AddPcPathsAsync(captured).ConfigureAwait(false);
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            _statusText.Text = count > 0 ? $"Отправлено в LuminaDrop: {count}" : "Выберите файлы или папку";
                        });
                    });
                }
                else
                {
                    _statusText.Text = "Выберите файлы или папку";
                }
            }
        }
    }

    private void HideDropCatcher()
    {
        try { _dropGuardTimer?.Stop(); } catch { }
        try { _dropCatcher?.Hide(); } catch { }
        try { _ = _webView?.CoreWebView2?.ExecuteScriptAsync("document.getElementById('wendyRoomShell')?.classList.remove('is-dragover'); document.getElementById('dropChatShell')?.classList.remove('is-dragover');"); } catch { }
    }

    private bool IsCursorInsideContentHost()
    {
        if (_contentHost == null || !IsVisible || !GetCursorPos(out NativePoint pt))
            return false;
        Point topLeft = _contentHost.PointToScreen(new Point(0, 0));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        double widthPx = _contentHost.ActualWidth * dpiX;
        double heightPx = _contentHost.ActualHeight * dpiY;
        return pt.X >= topLeft.X && pt.X <= topLeft.X + widthPx &&
               pt.Y >= topLeft.Y && pt.Y <= topLeft.Y + heightPx;
    }

    private void ShowDropCatcher()
    {
        if (_contentHost == null || !IsVisible) return;
        if (_dropCatcher == null)
        {
            _dropCatcher = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ShowInTaskbar = false,
                ShowActivated = false,
                Focusable = false,
                ResizeMode = ResizeMode.NoResize,
                AllowDrop = true,
                Owner = this
            };
            _dropCatcher.DragEnter += OnWindowDragEnter;
            _dropCatcher.DragOver += OnWindowDragOver;
            _dropCatcher.DragLeave += (_, _) =>
            {
                if (!IsCursorInsideContentHost())
                    HideDropCatcher();
            };
            _dropCatcher.Drop += OnWindowDrop;

            _dropGuardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _dropGuardTimer.Tick += (_, _) =>
            {
                bool lDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool rDown = (GetAsyncKeyState(0x02) & 0x8000) != 0;
                if ((!lDown && !rDown) || !IsCursorInsideContentHost())
                    HideDropCatcher();
            };
        }

        Point topLeft = _contentHost.PointToScreen(new Point(0, 0));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        _dropCatcher.Left = topLeft.X / dpiX;
        _dropCatcher.Top = topLeft.Y / dpiY;
        _dropCatcher.Width = _contentHost.ActualWidth;
        _dropCatcher.Height = _contentHost.ActualHeight;
        if (!_dropCatcher.IsVisible) _dropCatcher.Show();
        _dropGuardTimer?.Start();
    }
}
