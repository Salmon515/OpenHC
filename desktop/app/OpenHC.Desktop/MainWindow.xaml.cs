using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenHC.Core;
using OpenHC.Desktop.Admin;
using OpenHC.Desktop.Audio;
using OpenHC.Desktop.Video;
using OpenHC.Desktop.Wireless;

namespace OpenHC.Desktop;

public sealed partial class MainWindow : Window
{
    private const string DefaultHint =
        "用数据线连接华为/荣耀手机，手机选「传输文件」，关闭 USB 调试，然后点右上角「连接手机」。";

    private AppSettings _settings;
    private readonly StringBuilder _uiLog = new();
    private readonly Dictionary<uint, PointerState> _pointers = new();
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly DispatcherTimer _pointerMoveTimer;

    private ISessionHost? _host;
    private H264Player? _player;
    private PcmAudioPlayer? _audioPlayer;
    private PcmMicCapture? _micCapture;
    private TrayIcon? _tray;
    private bool _exitRequested;
    private bool _hiddenToTray;
    private SettingsPage? _settingsPage;
    private WirelessPlatform? _wirelessPlatform;
    private readonly HashSet<ulong> _pairAttempted = new();
    private bool _autoPairTried;
    private bool _systemBluetoothPaired;
    private int _autoPairStarted;
    private bool _skipFirewall;
    private bool _fullScreen;
    private bool _carInfoSent;
    private bool _pointerMovePending;
    private int _nextPointerId = 1;
    private int _videoWidth;
    private int _videoHeight;
    private int _videoFps = 30;

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        _pointerMoveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _pointerMoveTimer.Tick += (_, _) => FlushPointerMove();

        // 不强制主题：跟随 Windows 的深色/浅色设置，系统切换时刷新标题栏按钮颜色。
        Root.ActualThemeChanged += (_, _) =>
        {
            UpdateTitleBarColors();
            AppLog.Info($"主题已切换：{Root.ActualTheme}");
        };
        Root.Loaded += (_, _) =>
        {
            UpdateTitleBarColors();
            AppLog.Info($"主题：{Root.ActualTheme}（系统深色={IsSystemDarkTheme()}）");
        };

        AppLog.Init();
        AppLog.LogLine += line => DispatcherQueue.TryEnqueue(() => AppendLog(line));
        AppLog.Info($"OpenHC 电脑版启动，日志：{AppLog.FilePath}");
        ConfigureTitleBar();

        try
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        }
        catch
        {
        }

        // 托盘图标常驻：不管设置的关闭行为是什么，都能从托盘恢复或退出。
        EnsureTray();

        TouchLayer.SizeChanged += (_, _) => UpdateViewport();
        Player.SizeChanged += (_, _) => UpdateViewport();
        EmptyState.SizeChanged += (_, _) => UpdateEmptyLayout();
        Closed += OnWindowClosed;
        try { AppWindow.Closing += OnAppWindowClosing; }
        catch (Exception e) { AppLog.Warn("注册关闭事件失败：" + e.Message); }

        UpdateIdentitySummary();
        if (string.IsNullOrWhiteSpace(_settings.IdentityPath))
        {
            SetStatus("未连接", "还没有选择身份文件：点「设置」选择 openhc-identity.json。", false);
        }
        AppLog.Info($"身份文件：{_settings.IdentityPath ?? "（未选择）"}");
    }

    // ---------------------------------------------------------------- 标题栏/外观

    /// <summary>
    /// 沉浸式标题栏：内容延伸到标题栏区域，Mica 背景（Win11），自绘拖动区；
    /// 系统的三颗按钮仍然由 Windows 画面，位置和行为不变。
    /// </summary>
    private void ConfigureTitleBar()
    {
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarDragRegion);
        }
        catch (Exception e)
        {
            AppLog.Warn("启用沉浸式标题栏失败：" + e.Message);
        }

        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "openhc.ico");
            if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);

            var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "openhc.png");
            if (File.Exists(pngPath))
                TitleBarIcon.Source = new BitmapImage(new Uri("file:///" + pngPath.Replace('\\', '/')));
        }
        catch (Exception e)
        {
            AppLog.Warn("设置应用图标失败：" + e.Message);
        }

        try
        {
            var titleBar = AppWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            UpdateTitleBarColors();
        }
        catch (Exception e)
        {
            AppLog.Warn("设置标题栏颜色失败：" + e.Message);
        }

        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
                Root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
        }
        catch (Exception e)
        {
            AppLog.Warn("Mica 背景不可用：" + e.Message);
        }
    }

    private void UpdateTitleBarColors()
    {
        try
        {
            var dark = Root.ActualTheme == ElementTheme.Dark ||
                       (Root.ActualTheme == ElementTheme.Default && IsSystemDarkTheme());
            var titleBar = AppWindow.TitleBar;
            titleBar.ButtonHoverBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x24, 0x00, 0x00, 0x00);
        }
        catch (Exception e)
        {
            AppLog.Warn("更新标题栏颜色失败：" + e.Message);
        }
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int light)
                return light == 0;
        }
        catch
        {
        }
        return Application.Current.RequestedTheme == ApplicationTheme.Dark;
    }

    // ---------------------------------------------------------------- 连接流程

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null)
        {
            if (_host is WirelessSessionHost) return;
            await DisconnectAsync("已断开");
            return;
        }
        await ConnectAsync();
    }

    private async void WirelessButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null)
        {
            if (_host is not WirelessSessionHost) return;
            await DisconnectAsync("已断开");
            return;
        }
        await ConnectWirelessAsync();
    }

    private async Task ConnectAsync()
    {
        var identityPath = _settings.IdentityPath;
        if (string.IsNullOrWhiteSpace(identityPath) || !File.Exists(identityPath))
        {
            SetStatus("还没有选择身份文件", "先选择 openhc-identity.json。", false);
            await ShowMessageAsync("需要身份文件",
                "和安卓版一样，OpenHC 需要你自己车机导出的 openhc-identity.json。\n\n" +
                "点「设置」，在「身份文件」里选择它。仓库里的 identity.example.json 只是格式示例，不能连真机。");
            ShowSettingsPage();
            return;
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(identityPath);
        }
        catch (Exception e)
        {
            AppLog.Error("读身份文件失败", e);
            await ShowMessageAsync("读不了身份文件", e.Message);
            return;
        }

        int port;
        try
        {
            port = PickPort(_settings.ControlPort);
        }
        catch (Exception e)
        {
            AppLog.Error("选端口失败", e);
            await ShowMessageAsync("端口不可用", e.Message);
            return;
        }
        if (port != _settings.ControlPort)
            AppLog.Warn($"控制端口 {_settings.ControlPort} 被占用，本次改用 {port}");

        SessionHost host;
        try
        {
            host = new SessionHost(new SessionOptions
            {
                IdentityJson = json,
                BluetoothAddress = _settings.BluetoothAddress,
                LocalIp = _settings.LocalIp,
                ControlPort = port,
                Width = _settings.Width,
                Height = _settings.Height,
                Fps = _settings.Fps,
                Dpi = _settings.Dpi,
                Density = _settings.Density,
                Gop = Math.Clamp(_settings.Fps * 2, 30, 600),
                Bitrate = 0,
                Touch = _settings.Touch,
                KeyInput = true,
                MediaKeyInput = false,
                TrustFile = AppPaths.TrustFile,
            });
        }
        catch (Exception e)
        {
            AppLog.Error("创建会话失败", e);
            await ShowMessageAsync("配置不正确", e.Message);
            return;
        }

        _host = host;
        _carInfoSent = false;
        _pointers.Clear();
        DisposeWirelessPlatform();
        Subscribe(host);
        ResetForConnect(port);
        try
        {
            host.Start();
        }
        catch (Exception e)
        {
            _host = null;
            AppLog.Error("启动会话失败", e);
            await ShowMessageAsync("启动会话失败", e.Message);
            await DisconnectAsync("未连接");
        }
    }

    private async Task ConnectWirelessAsync()
    {
        var identityPath = _settings.IdentityPath;
        if (string.IsNullOrWhiteSpace(identityPath) || !File.Exists(identityPath))
        {
            SetStatus("还没有选择身份文件", "先选择 openhc-identity.json。", false);
            await ShowMessageAsync("需要身份文件",
                "和安卓版一样，OpenHC 需要你自己车机导出的 openhc-identity.json。\n\n" +
                "点「设置」，在「身份文件」里选择它。仓库里的 identity.example.json 只是格式示例，不能连真机。");
            ShowSettingsPage();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.WirelessPassword))
        {
            await ShowMessageAsync("需要 WiFi 密码",
                "无线连接要让手机加入电脑所在的 WiFi，需要 WiFi 密码。\n\n" +
                "点「设置」，在「无线（同一 WiFi）」里填写 WiFi 密码；WiFi 名称留空会使用电脑当前连接的 WiFi。\n" +
                "手机不需要关闭 USB 调试。");
            ShowSettingsPage();
            return;
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(identityPath);
        }
        catch (Exception e)
        {
            AppLog.Error("读身份文件失败", e);
            await ShowMessageAsync("读不了身份文件", e.Message);
            return;
        }

        var bluetooth = WirelessPlatform.LocalBluetoothAddress();
        if (string.IsNullOrWhiteSpace(bluetooth))
        {
            await ShowMessageAsync("没有可用的蓝牙",
                "无线连接需要电脑的蓝牙和 WiFi：电脑没有蓝牙适配器，或蓝牙被关闭了。\n" +
                "请在 Windows 设置里打开蓝牙后重试。");
            return;
        }

        WirelessPlatform platform;
        WirelessSessionHost host;
        try
        {
            platform = new WirelessPlatform(new WirelessNetworkSettings
            {
                Ssid = _settings.WirelessSsid,
                Password = _settings.WirelessPassword,
                Band = _settings.WirelessBand,
            });
            host = new WirelessSessionHost(new WirelessOptions
            {
                IdentityJson = json,
                BluetoothAddress = bluetooth,
                Width = _settings.Width,
                Height = _settings.Height,
                Fps = _settings.Fps,
                Dpi = _settings.Dpi,
                Density = _settings.Density,
                Gop = Math.Clamp(_settings.Fps * 2, 30, 600),
                Bitrate = 0,
                Touch = _settings.Touch,
                KeyInput = true,
                MediaKeyInput = false,
                Audio = _settings.Audio,
                Mic = _settings.Mic,
                TrustFile = AppPaths.TrustFile,
            }, platform);
        }
        catch (Exception e)
        {
            AppLog.Error("创建无线会话失败", e);
            await ShowMessageAsync("创建无线会话失败", e.Message);
            return;
        }

        _wirelessPlatform = platform;
        _autoPairTried = false;
        _systemBluetoothPaired = false;
        Interlocked.Exchange(ref _autoPairStarted, 0);
        lock (_pairAttempted) _pairAttempted.Clear();
        platform.RfcommAccepted += (id, address) => _ = EnsurePhonePairedAsync(platform, address);
        _host = host;
        _carInfoSent = false;
        _pointers.Clear();
        Subscribe(host);
        SubscribeWireless(host);
        ResetForConnect(0, wireless: true);
        AppLog.Info($"无线连接：电脑蓝牙 {bluetooth}，WiFi={(string.IsNullOrWhiteSpace(_settings.WirelessSsid) ? "当前 WiFi" : _settings.WirelessSsid)}，频段 {_settings.WirelessBand} GHz");

        // 先加防火墙规则，再开监听/显示二维码：否则手机第一次连进来时规则还没生效，会等到超时。
        if (!_skipFirewall)
        {
            var firewall = await AdminTasks.EnsureFirewallAsync(AppLog.Info);
            if (!firewall.Ok) AppLog.Warn("防火墙：" + firewall.Message);
        }

        try
        {
            host.Start();
        }
        catch (Exception e)
        {
            _host = null;
            DisposeWirelessPlatform();
            SetSessionButtons(false);
            AppLog.Error("启动无线会话失败", e);
            await ShowMessageAsync("启动无线会话失败", e.Message);
            return;
        }
    }

    /// <summary>给命令行 --wireless 用：跳过 UAC/防火墙，直接起蓝牙配对。</summary>
    internal void StartWirelessForTest()
    {
        _skipFirewall = true;
        if (string.IsNullOrWhiteSpace(_settings.WirelessPassword)) _settings.WirelessPassword = "test-only";
        _ = ConnectWirelessAsync();
    }

    private void SubscribeWireless(WirelessSessionHost host)
    {
        DisposeAudio();
        _audioPlayer = new PcmAudioPlayer(AppLog.Info);
        host.AudioEvent += message => AppLog.Info("音频：" + message);
        host.AudioPacket += (data, rate, channels, bits, codec, order, route) =>
        {
            try { _audioPlayer?.Push(data, rate, channels, bits, codec, order); }
            catch (Exception e) { AppLog.Warn("音频播放失败：" + e.Message); }
        };
        host.MicEvent += message => AppLog.Info("麦克风：" + message);
        host.MicStarted += (sampleRate, channels, codec) => EnqueueUi(() =>
        {
            if (!string.Equals(codec, "PCM", StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Warn($"麦克风：手机要 {codec}，当前只支持 PCM");
                return;
            }
            _micCapture ??= new PcmMicCapture(data => host.SendMicAudio(data), AppLog.Warn);
            _micCapture.Start(sampleRate, channels);
        });
        host.MicStopped += () => EnqueueUi(() => _micCapture?.Stop());

        host.PairingReady += (qrCode, pinCode) => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            ShowPairing(host, qrCode, pinCode);
        });
        host.WirelessStatus += message => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            AppLog.Info(message);
            SetStatus(message, null, true);
        });
    }

    private void ShowPairing(WirelessSessionHost host, string qrCode, string pinCode)
    {
        if (!ReferenceEquals(_host, host)) return;
        try
        {
            QrCodeImage.Draw(QrCanvas, qrCode);
            QrPanel.Visibility = Visibility.Visible;
        }
        catch (Exception e)
        {
            AppLog.Error("生成二维码失败", e);
        }
        PinText.Text = string.Join(" ", pinCode.ToCharArray());
        PinText.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Visible;
        Player.Visibility = Visibility.Collapsed;
        AppLog.Info("无线配对二维码已就绪（蓝牙控制监听已开好）");
        SetStatus("用手机 HiCar 扫码连接",
            "手机和电脑连同一个 WiFi；第一次连入时如果手机弹出系统蓝牙配对，请点「配对」确认；USB 调试可以继续开着。", false);
        EmptyState.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void UpdateEmptyLayout()
    {
        var viewportWidth = EmptyState.ActualWidth;
        var viewportHeight = EmptyState.ActualHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0) return;

        var padding = viewportWidth < 632 ? 12 : 16;
        var width = Math.Clamp(viewportWidth - 2 * padding, 0, 900);
        var height = viewportHeight - 2 * padding;
        var showQr = QrPanel.Visibility == Visibility.Visible;
        var compact = width < 600;
        var sideBySide = showQr && (!compact || (width >= 380 && height < 460));
        var qrLimit = Math.Min(280, sideBySide ? width * 0.43 : width);
        var horizontalGap = compact ? 16 : 24;
        const double verticalGap = 16;

        EmptyViewport.MinHeight = viewportHeight;
        EmptyViewport.Padding = new Thickness(padding);
        EmptyLayout.Width = width;
        EmptyTitle.Text = showQr ? "用手机 HiCar 扫描二维码" : "把华为手机投到电脑上";
        EmptyTitle.FontSize = compact ? 20 : 24;
        PinText.FontSize = compact ? 28 : 32;
        TextPanel.Spacing = compact ? 6 : 8;
        Grid.SetColumnSpan(QrPanel, sideBySide ? 1 : 2);
        QrPanel.Margin = sideBySide ? new Thickness(0, 0, horizontalGap, 0) : new Thickness(0, 0, 0, verticalGap);
        Grid.SetRow(TextPanel, sideBySide ? 0 : 1);
        Grid.SetColumn(TextPanel, sideBySide ? 1 : 0);
        Grid.SetColumnSpan(TextPanel, sideBySide ? 1 : 2);
        var minQrSize = Math.Min(160, qrLimit);
        var qrSize = Math.Clamp(height, minQrSize, qrLimit);
        TextPanel.Width = Math.Min(620, sideBySide ? width - qrSize - horizontalGap : width);
        if (!showQr) return;

        if (!sideBySide)
        {
            TextPanel.Measure(new Windows.Foundation.Size(TextPanel.Width, double.PositiveInfinity));
            qrSize = Math.Clamp(height - TextPanel.DesiredSize.Height - verticalGap, minQrSize, qrLimit);
        }
        // 保留足够的扫码尺寸。窗口再矮时由 ScrollViewer 显示剩余内容。
        QrSize.Width = QrSize.Height = Math.Floor(qrSize);
    }

    /// <summary>
    /// 手机通过蓝牙连进来后，如果系统里还没配对，就由电脑主动发起 SSP 配对；
    /// 手机侧会弹系统配对确认。这和 OpenHC 自己的 6 位连接码是两回事。
    /// </summary>
    private async Task EnsurePhonePairedAsync(WirelessPlatform platform, string addressText)
    {
        try
        {
            if (!ReferenceEquals(_wirelessPlatform, platform)) return;

            if (!BluetoothPairing.TryParseAddress(addressText, out var address) || address == 0)
            {
                AppLog.Warn("蓝牙：没拿到手机地址，跳过自动配对");
                return;
            }

            lock (_pairAttempted)
            {
                if (!_pairAttempted.Add(address)) return;
            }

            AppLog.Info($"蓝牙：对端 {BluetoothPairing.FormatAddress(address)}，检查系统配对状态…");
            try
            {
                if (await BluetoothPairing.IsPairedAsync(address))
                {
                    NoteSystemBluetoothPaired(platform);
                    AppLog.Info("蓝牙：手机和电脑已经配对");
                    return;
                }
            }
            catch (Exception e)
            {
                AppLog.Warn("蓝牙：查询配对状态失败：" + e.Message);
            }

            // 一次无线会话只主动配对一次；认证子通道再连进来时别重复弹手机确认。
            if (Interlocked.Exchange(ref _autoPairStarted, 1) == 1) return;
            _autoPairTried = true;
            AppLog.Info("蓝牙：手机未配对，电脑主动发起系统配对（手机会弹配对确认）");
            EnqueueUi(() => SetStatus("正在配对蓝牙…",
                "电脑正在发起系统蓝牙配对，请在手机上点「配对」确认；这不是 OpenHC 的 6 位连接码。", true));

            var result = await BluetoothPairing.PairAsync(
                address, "手机", ShowPairingPromptAsync, AppLog.Info, CancellationToken.None);

            if (result.Success) NoteSystemBluetoothPaired(platform);

            if (result.Success && result.AlreadyPaired)
            {
                AppLog.Info("蓝牙：" + result.Message);
                return;
            }

            if (result.Success)
            {
                AppLog.Info("蓝牙：" + result.Message);
                EnqueueUi(() => SetStatus("蓝牙配对成功",
                    "请重新点「无线连接」，再用手机 HiCar 扫码。", false));
                await ShowMessageAsync("蓝牙配对成功",
                    "电脑和手机已经完成系统蓝牙配对。\n\n" +
                    "请在手机上重新打开 HiCar（或再点一次「无线连接」重新扫码）。");
            }
            else
            {
                AppLog.Warn("蓝牙：" + result.Message);
                EnqueueUi(() => SetStatus("蓝牙配对失败",
                    result.Message + "。也可以在「设置」里打开 Windows 蓝牙设置手动配对。", false));
                await ShowMessageAsync("蓝牙配对失败",
                    result.Message + "\n\n也可以在「设置 → 打开 Windows 蓝牙设置」里手动配对，然后重新扫码。");
            }
        }
        catch (Exception e)
        {
            AppLog.Error("蓝牙：自动配对出错", e);
        }
    }

    private void NoteSystemBluetoothPaired(WirelessPlatform platform) => EnqueueUi(() =>
    {
        if (ReferenceEquals(_wirelessPlatform, platform)) _systemBluetoothPaired = true;
    });

    /// <summary>只负责把回调排到 UI 线程；不像 OnUi 那样依赖当前会话存在。</summary>
    private void EnqueueUi(Action action)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                AppLog.Error("界面回调出错", e);
            }
        });
    }

    /// <summary>配对过程中需要用户在电脑上配合时弹的小窗（输入/显示/核对配对码）。</summary>
    private async Task<BluetoothPairing.Answer> ShowPairingPromptAsync(
        BluetoothPairing.Prompt prompt, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<BluetoothPairing.Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
            {
                var acquired = false;
                try
                {
                    await _dialogGate.WaitAsync(cancellationToken);
                    acquired = true;

                    var pinBox = prompt.Kind == BluetoothPairing.PromptKind.ProvidePin
                        ? new TextBox { PlaceholderText = "手机上显示的配对码", MaxLength = 16 }
                        : null;

                    var dialog = new ContentDialog
                    {
                        Title = prompt.Kind switch
                        {
                            BluetoothPairing.PromptKind.ProvidePin => "输入蓝牙配对码",
                            BluetoothPairing.PromptKind.DisplayPin => "在手机上输入配对码",
                            _ => "核对蓝牙配对码",
                        },
                        Content = (object?)pinBox ?? new TextBlock
                        {
                            Text = prompt.Kind == BluetoothPairing.PromptKind.DisplayPin
                                ? $"电脑显示的配对码：{prompt.Pin}\n\n请在手机上输入这个配对码，然后点「已完成」。"
                                : $"手机显示的配对码：{prompt.Pin}\n\n和手机上的配对码一致吗？",
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = 460,
                        },
                        PrimaryButtonText = prompt.Kind == BluetoothPairing.PromptKind.ProvidePin
                            ? "配对"
                            : prompt.Kind == BluetoothPairing.PromptKind.DisplayPin ? "已完成" : "一致",
                        CloseButtonText = prompt.Kind == BluetoothPairing.PromptKind.ProvidePin ? "取消" : "不一致",
                        DefaultButton = ContentDialogButton.Primary,
                        XamlRoot = Root.XamlRoot,
                    };

                    var result = await dialog.ShowAsync();
                    var accept = result == ContentDialogResult.Primary;
                    tcs.TrySetResult(new BluetoothPairing.Answer(accept, accept ? pinBox?.Text.Trim() : null));
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
                finally
                {
                    if (acquired) _dialogGate.Release();
                }
            }))
        {
            tcs.TrySetResult(new BluetoothPairing.Answer(false, null));
        }

        using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        try
        {
            return await tcs.Task;
        }
        catch (OperationCanceledException)
        {
            return new BluetoothPairing.Answer(false, null);
        }
    }

    private void SetSessionButtons(bool wireless)
    {
        var active = _host != null;
        BackButton.Visibility = Visibility.Collapsed;
        ConnectButton.Content = "有线连接";
        ConnectButton.IsEnabled = !active;
        ConnectButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        WirelessButton.Content = "无线连接";
        WirelessButton.IsEnabled = !active;
        WirelessButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        DisconnectButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DisposeWirelessPlatform()
    {
        var platform = _wirelessPlatform;
        _wirelessPlatform = null;
        try
        {
            platform?.Dispose();
        }
        catch (Exception e)
        {
            AppLog.Warn("关闭无线平台时出错：" + e.Message);
        }
    }

    private void Subscribe(ISessionHost host)
    {
        host.Log += message => AppLog.Info(message);
        host.ControlListening += port => OnUi(() => _ = HandleControlListeningAsync(host, port));
        host.PhoneConnected += phoneIp => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            SetStatus("手机已连上", $"手机地址 {phoneIp}，等待认证…", true);
        });
        host.AuthStarted += mode => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            AppLog.Info("认证开始：" + mode);
        });
        host.PinCode += pin => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            ShowPin(pin);
        });
        host.Authenticated += mode => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            PinText.Visibility = Visibility.Collapsed;
            SetStatus("认证成功，正在协商投屏…", "手机已通过认证。", true);
            AppLog.Info("认证成功：" + mode);
        });
        host.DeviceSessionReady += keepAlive => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            AppLog.Info("设备会话就绪，保活：" + keepAlive);
        });
        host.ProjectionRequested += port => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            AppLog.Info("手机通告投屏端口 " + port);
            SetStatus("正在连接投屏…", "手机已开始投屏协商。", true);
        });
        host.VideoNegotiated += (width, height, fps, touch, key) => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            OnVideoNegotiated(width, height, fps, touch, key);
        });
        host.PlayAccepted += () => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            SetStatus("手机已接受播放，等待画面…", "正在等待第一帧。", true);
            UpdateViewport();
        });
        host.VideoStarted += () => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            OnVideoStarted();
        });
        host.ProjectionPaused += () => OnUi(() =>
        {
            if (!ReferenceEquals(_host, host)) return;
            SetStatus("手机暂停了投屏", "在手机上点「车机」图标可以恢复投屏。", false);
        });
        host.Diagnostic += (layer, message) => AppLog.Warn($"诊断（{layer}）：{message}");
        host.Ended += reason => OnUi(() => _ = HandleEndedAsync(host, reason));
        host.VideoFrame += (data, pts, keyFrame) => Volatile.Read(ref _player)?.Enqueue(data, pts, keyFrame);
    }

    private async Task HandleControlListeningAsync(ISessionHost host, int port)
    {
        if (!ReferenceEquals(_host, host)) return;
        var carInfo = host.CarInfo;
        if (carInfo == null) return;
        AppLog.Info($"控制监听已就绪：0.0.0.0:{port}");
        SetStatus("正在唤醒手机…", "正在发送 carInfo 并配置 USB 网卡；会弹出管理员授权（UAC）。", true);

        AdminResult result;
        try
        {
            result = await AdminTasks.PrepareConnectionAsync(carInfo, _settings.LocalIp, AppLog.Info);
        }
        catch (Exception e)
        {
            result = new AdminResult(false, $"{e.GetType().Name}: {e.Message}");
        }

        if (!ReferenceEquals(_host, host)) return;
        _carInfoSent = result.CarInfoSent;

        if (!result.Ok)
        {
            AppLog.Error("准备 USB 连接失败：" + result.Message);
            SetStatus("连接失败", result.Message, false);
            await ShowMessageAsync("连接失败", result.Message);
            await DisconnectAsync(result.CarInfoSent ? "连接失败：请拔插手机后重试" : "连接失败");
            return;
        }

        SetStatus("等待手机连接…",
            "USB 网卡已就绪。首次连接手机上可能要先点「连接」，然后输入连接码。", true);
    }

    private async Task HandleEndedAsync(ISessionHost host, string reason)
    {
        if (!ReferenceEquals(_host, host)) return;
        _host = null;
        var platform = _wirelessPlatform;
        _wirelessPlatform = null;
        var sent = _carInfoSent;
        _carInfoSent = false;

        DisposePlayer();
        DisposeAudio();
        _pointers.Clear();
        PinText.Visibility = Visibility.Collapsed;
        QrPanel.Visibility = Visibility.Collapsed;
        Progress.IsActive = false;
        SetSessionButtons(false);
        EmptyState.Visibility = Visibility.Visible;
        Player.Visibility = Visibility.Collapsed;

        var bluetoothFailure = platform != null &&
            (reason.Contains("蓝牙控制通道失败", StringComparison.Ordinal) ||
             reason.Contains("认证", StringComparison.Ordinal));
        var paired = _systemBluetoothPaired;
        var hint = bluetoothFailure
            ? paired
                ? "Windows 已确认系统蓝牙配对。可在「日志」查看连接停在哪一步。"
                : _autoPairTried
                    ? "电脑已经主动发起蓝牙配对：请在手机上确认配对，然后重新点「无线连接」扫码。"
                    : "如果手机提示未配对，电脑会在手机连入时自动发起配对；也可以在「设置」里打开 Windows 蓝牙设置手动配对。"
            : sent
                ? "如果还要连，请拔下手机，等 5 秒再插，然后重新点「连接手机」。"
                : "点「连接手机」或「无线连接」可以重试。";
        SetStatus("连接结束：" + reason, hint, false);
        AppLog.Warn("会话结束：" + reason);

        try
        {
            await Task.Run(host.Close);
        }
        catch (Exception e)
        {
            AppLog.Warn("关闭会话时出错：" + e.Message);
        }

        try
        {
            platform?.Dispose();
        }
        catch (Exception e)
        {
            AppLog.Warn("关闭无线平台时出错：" + e.Message);
        }

        if (bluetoothFailure && !paired && !_autoPairTried) await ShowBluetoothPairingHelpAsync();
    }

    private async Task DisconnectAsync(string status)
    {
        var host = _host;
        _host = null;
        var platform = _wirelessPlatform;
        _wirelessPlatform = null;
        _carInfoSent = false;
        _pointers.Clear();
        DisposePlayer();
        DisposeAudio();

        PinText.Visibility = Visibility.Collapsed;
        QrPanel.Visibility = Visibility.Collapsed;
        Progress.IsActive = false;
        SetSessionButtons(false);
        EmptyState.Visibility = Visibility.Visible;
        Player.Visibility = Visibility.Collapsed;
        SetStatus(status, DefaultHint, false);

        if (host != null)
        {
            try
            {
                host.Stop();
                await Task.Run(host.Close);
            }
            catch (Exception e)
            {
                AppLog.Warn("断开时出错：" + e.Message);
            }
        }

        try
        {
            platform?.Dispose();
        }
        catch (Exception e)
        {
            AppLog.Warn("关闭无线平台时出错：" + e.Message);
        }
    }

    private void ResetForConnect(int port, bool wireless = false)
    {
        EmptyState.Visibility = Visibility.Visible;
        Player.Visibility = Visibility.Collapsed;
        PinText.Visibility = Visibility.Collapsed;
        QrPanel.Visibility = Visibility.Collapsed;
        Progress.IsActive = true;
        SetSessionButtons(wireless);
        if (wireless)
            SetStatus("正在打开蓝牙服务…", "手机和电脑连同一个 WiFi；USB 调试可以继续开着。", true);
        else
            SetStatus("正在启动会话…", $"正在打开控制监听（端口 {port}）…", true);
    }

    private void ShowPin(string pin)
    {
        PinText.Text = string.Join(" ", pin.ToCharArray());
        PinText.Visibility = Visibility.Visible;
        SetStatus("首次配对：在手机上输入连接码",
            "手机弹出了 6 位连接码输入框，输入上面显示的数字。", true);
        AppLog.Info("首次配对：请在小屏上输入连接码");
    }

    private void OnVideoNegotiated(int width, int height, int fps, bool touchInput, bool keyInput)
    {
        _videoWidth = width;
        _videoHeight = height;
        _videoFps = fps is > 0 and <= 240 ? fps : 30;

        if (_player == null)
        {
            _player = new H264Player(Player, DispatcherQueue, AppLog.Info);
            _player.VideoSizeChanged += OnVideoSizeChanged;
            _player.Failed += message => DispatcherQueue.TryEnqueue(() =>
                SetStatus("视频解码失败", message, false));
        }
        _player.Configure(width, height, _videoFps);
        UpdateViewport();

        SetStatus($"投屏参数：{width}×{height}@{_videoFps}",
            touchInput ? "等待手机开始推流…" : "手机这次不允许触摸操作。", true);
        AppLog.Info($"投屏参数：{width}x{height}@{_videoFps}，触摸={touchInput}，按键={keyInput}");
    }

    private void OnVideoSizeChanged(int width, int height)
    {
        _videoWidth = width;
        _videoHeight = height;
        UpdateViewport();
    }

    private void OnVideoStarted()
    {
        EmptyState.Visibility = Visibility.Collapsed;
        Player.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Visible;
        Progress.IsActive = false;
        PinText.Visibility = Visibility.Collapsed;
        QrPanel.Visibility = Visibility.Collapsed;
        SetStatus("投屏中", "", false);
        UpdateViewport();
        AppLog.Info("收到首帧，开始出画面");

        var mode = _wirelessPlatform != null ? "wireless" : "wired";
        if (!string.Equals(_settings.LastConnectionMode, mode, StringComparison.Ordinal))
        {
            _settings.LastConnectionMode = mode;
            try { _settings.Save(); } catch (Exception e) { AppLog.Warn("保存连接方式失败：" + e.Message); }
        }
    }

    private void UpdateViewport()
    {
        var host = _host;
        if (host == null) return;
        var viewWidth = (int)Math.Round(TouchLayer.ActualWidth);
        var viewHeight = (int)Math.Round(TouchLayer.ActualHeight);
        var videoWidth = _player?.NaturalVideoWidth ?? 0;
        var videoHeight = _player?.NaturalVideoHeight ?? 0;
        if (videoWidth <= 0) videoWidth = _videoWidth;
        if (videoHeight <= 0) videoHeight = _videoHeight;
        if (viewWidth > 0 && viewHeight > 0 && videoWidth > 0 && videoHeight > 0)
            host.SetViewport(viewWidth, viewHeight, videoWidth, videoHeight);
    }

    private void DisposePlayer()
    {
        var player = _player;
        _player = null;
        player?.Dispose();
        _videoWidth = 0;
        _videoHeight = 0;
    }

    private void DisposePlayerDeferred()
    {
        var player = _player;
        _player = null;
        _videoWidth = 0;
        _videoHeight = 0;
        player?.DisposeDeferred();
    }

    // ---------------------------------------------------------------- 触摸/鼠标

    private sealed class PointerState
    {
        public required int Id { get; init; }
        public float X { get; set; }
        public float Y { get; set; }
    }

    private void DisposeAudio()
    {
        DisposeMic();
        var audio = _audioPlayer;
        _audioPlayer = null;
        try { audio?.Dispose(); } catch (Exception e) { AppLog.Warn("关闭音频时出错：" + e.Message); }
    }

    private void DisposeAudioDeferred()
    {
        var mic = _micCapture;
        _micCapture = null;
        var audio = _audioPlayer;
        _audioPlayer = null;
        if (mic == null && audio == null) return;
        _ = Task.Run(() =>
        {
            try { mic?.Dispose(); } catch (Exception e) { AppLog.Warn("关闭麦克风时出错：" + e.Message); }
            try { audio?.Dispose(); } catch (Exception e) { AppLog.Warn("关闭音频时出错：" + e.Message); }
        });
    }

    private void DisposeMic()
    {
        var mic = _micCapture;
        _micCapture = null;
        try { mic?.Dispose(); } catch (Exception e) { AppLog.Warn("关闭麦克风时出错：" + e.Message); }
    }

    // ---------------------------------------------------------------- 底部返回键
    // 手机多模态输入的 OpenHarmony 键码：BACK=2。

    private void NavBack_Click(object sender, RoutedEventArgs e) => SendPhoneKey(2);

    private void SendPhoneKey(int keyCode)
    {
        var host = _host;
        if (host == null) return;
        try
        {
            host.KeyDown(keyCode, 0);
            host.KeyUp(keyCode, 0);
        }
        catch (Exception e)
        {
            AppLog.Warn($"发送按键 {keyCode} 失败：" + e.Message);
        }
    }

    private void TouchLayer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var host = _host;
        if (host == null) return;

        var point = e.GetCurrentPoint(TouchLayer);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            return;

        if (_pointers.ContainsKey(e.Pointer.PointerId)) return;
        var id = AllocatePointerId();
        if (id <= 0) return;
        FlushPointerMove();

        var state = new PointerState
        {
            Id = id,
            X = (float)point.Position.X,
            Y = (float)point.Position.Y,
        };
        _pointers[e.Pointer.PointerId] = state;
        TouchLayer.CapturePointer(e.Pointer);
        host.PointerDown(id, state.X, state.Y);
        e.Handled = true;
    }

    private void TouchLayer_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var host = _host;
        if (host == null) return;
        if (!_pointers.TryGetValue(e.Pointer.PointerId, out var state)) return;

        var point = e.GetCurrentPoint(TouchLayer);
        state.X = (float)point.Position.X;
        state.Y = (float)point.Position.Y;

        if (!_pointerMovePending)
        {
            _pointerMovePending = true;
            _pointerMoveTimer.Start();
        }
        e.Handled = true;
    }

    private void FlushPointerMove()
    {
        if (!_pointerMovePending) return;
        _pointerMoveTimer.Stop();
        _pointerMovePending = false;
        var host = _host;
        if (host == null || _pointers.Count == 0) return;

        var states = _pointers.Values.ToArray();
        var ids = states.Select(s => s.Id).ToArray();
        var xs = states.Select(s => s.X).ToArray();
        var ys = states.Select(s => s.Y).ToArray();
        host.PointerMove(ids, xs, ys);
    }

    private void TouchLayer_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var host = _host;
        FlushPointerMove();
        if (!_pointers.Remove(e.Pointer.PointerId, out var state)) return;

        var point = e.GetCurrentPoint(TouchLayer);
        state.X = (float)point.Position.X;
        state.Y = (float)point.Position.Y;
        host?.PointerUp(state.Id, state.X, state.Y);
        TouchLayer.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void TouchLayer_PointerCanceled(object sender, PointerRoutedEventArgs e) => CancelPointers();

    private void TouchLayer_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => CancelPointers();

    private void CancelPointers()
    {
        _pointerMoveTimer.Stop();
        _pointerMovePending = false;
        if (_pointers.Count == 0) return;
        _pointers.Clear();
        _host?.PointerCancel();
    }

    private int AllocatePointerId()
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var id = _nextPointerId;
            _nextPointerId = _nextPointerId >= 31 ? 1 : _nextPointerId + 1;
            if (!_pointers.Values.Any(p => p.Id == id)) return id;
        }
        return 0;
    }

    // ---------------------------------------------------------------- 设置/全屏/日志

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowSettingsPage();
        }
        catch (Exception ex)
        {
            AppLog.Error("打开设置失败", ex);
        }
    }

    private void ShowSettingsPage()
    {
        if (SettingsHost.Visibility == Visibility.Visible) return;
        var page = new SettingsPage(this, _settings, _host?.PeerCount ?? 0, () => _uiLog.ToString());
        _settingsPage = page;
        page.Saved += async result =>
        {
            CloseSettingsPage();
            await ApplySettingsAsync(result);
        };
        SettingsHost.Children.Clear();
        SettingsHost.Children.Add(page);
        SettingsHost.Visibility = Visibility.Visible;
        TitleBarAppArea.Visibility = Visibility.Collapsed;
        TitleBarSettingsArea.Visibility = Visibility.Visible;
        SettingsButton.Visibility = Visibility.Collapsed;
        AppLog.Info("打开设置页面");
    }

    private void CloseSettingsPage()
    {
        if (_settingsPage == null) return;
        _settingsPage = null;
        SettingsHost.Children.Clear();
        SettingsHost.Visibility = Visibility.Collapsed;
        TitleBarAppArea.Visibility = Visibility.Visible;
        TitleBarSettingsArea.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Visible;
        AppLog.Info("关闭设置页面");
    }

    private void SettingsBack_Click(object sender, RoutedEventArgs e) => _settingsPage?.CommitAndClose();

    private async Task ApplySettingsAsync(SettingsResult result)
    {
        var wasConnected = _host != null;
        if (result.ClearTrust)
        {
            if (wasConnected)
            {
                await ShowMessageAsync("请先断开连接", "清空配对记录前请先断开当前连接。");
            }
            else
            {
                try
                {
                    File.Delete(AppPaths.TrustFile);
                    AppLog.Info("已清空配对记录");
                }
                catch (Exception e)
                {
                    AppLog.Warn("清空配对记录失败：" + e.Message);
                }
            }
        }

        var identityChanged = !string.Equals(_settings.IdentityPath, result.Settings.IdentityPath,
            StringComparison.OrdinalIgnoreCase);
        _settings = result.Settings;
        try
        {
            _settings.Save();
        }
        catch (Exception e)
        {
            AppLog.Warn("保存设置失败：" + e.Message);
        }
        if (!StartupRegistration.SetEnabled(_settings.AutoStart))
            AppLog.Warn("更新开机自启设置失败（可能被安全软件拦截）。");
        UpdateIdentitySummary();

        if (wasConnected)
            AppLog.Info("设置已保存，连接参数会在下次连接时生效。");
        else if (identityChanged)
            AppLog.Info("身份文件已切换：" + (_settings.IdentityPath ?? "（未选择）"));
    }

    private void UpdateIdentitySummary()
    {
        var path = _settings.IdentityPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            FooterText.Text = "未选择身份文件";
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var host = document.RootElement.GetProperty("host");
            var brand = host.GetProperty("brand").GetString();
            var name = host.GetProperty("deviceName").GetString();
            var model = host.GetProperty("modelId").GetString() + host.GetProperty("subModelId").GetString();
            FooterText.Text = $"{brand} / {name} / 车型 {model}";
        }
        catch
        {
            FooterText.Text = Path.GetFileName(path);
        }
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        await DisconnectAsync("已断开");
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleFullScreen();
        args.Handled = true;
    }

    private void ExitFullScreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_fullScreen) SetFullScreen(false);
        args.Handled = true;
    }

    private void ToggleFullScreen() => SetFullScreen(!_fullScreen);

    private void SetFullScreen(bool fullScreen)
    {
        if (_fullScreen == fullScreen) return;
        _fullScreen = fullScreen;
        try
        {
            AppWindow.SetPresenter(fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        }
        catch (Exception e)
        {
            AppLog.Warn("切换全屏失败：" + e.Message);
            _fullScreen = false;
            return;
        }
        TitleBarDragRegion.Visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
        Footer.Visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
        FullScreenButton.Content = fullScreen ? "退出全屏" : "全屏 F11";
        UpdateViewport();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        DisposeTray();
        // 媒体/音频的 Dispose 可能等设备/解码器，放到后台后再退出，避免关窗时界面卡住。
        DisposePlayerDeferred();
        DisposeAudioDeferred();
        var host = _host;
        _host = null;
        var platform = _wirelessPlatform;
        _wirelessPlatform = null;
        if (host != null)
        {
            try
            {
                host.Stop();
                _ = Task.Run(() =>
                {
                    try { host.Close(); } catch { }
                    try { platform?.Dispose(); } catch { }
                });
            }
            catch
            {
            }
        }
        else if (platform != null)
        {
            _ = Task.Run(() =>
            {
                try { platform.Dispose(); } catch { }
            });
        }
        AppLog.Info("窗口已关闭");
    }

    // ---------------------------------------------------------------- 托盘/启动

    internal bool SettingsMinimizeToTray => _settings.MinimizeToTray;

    internal void StartHiddenToTray()
    {
        try
        {
            HideToTray();
        }
        catch (Exception e)
        {
            AppLog.Warn("启动到托盘失败：" + e.Message);
            Activate();
        }
    }

    internal void ApplyStartupWindowOptions()
    {
        if (_settings.AutoFullScreen && !_hiddenToTray && !_fullScreen) SetFullScreen(true);
    }

    internal void StartAutoConnect()
    {
        if (_host != null) return;
        var identity = _settings.IdentityPath;
        if (string.IsNullOrWhiteSpace(identity) || !File.Exists(identity)) return;

        if (_settings.LastConnectionMode == "wireless")
        {
            if (string.IsNullOrWhiteSpace(_settings.WirelessPassword)) return;
            AppLog.Info("按上次成功连接方式自动开始无线连接");
            _ = ConnectWirelessAsync();
        }
        else if (_settings.LastConnectionMode == "wired")
        {
            AppLog.Info("按上次成功连接方式自动开始有线连接");
            _ = ConnectAsync();
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exitRequested || !_settings.MinimizeToTray) return;
        try
        {
            HideToTray();
            args.Cancel = true;
        }
        catch (Exception e)
        {
            AppLog.Warn("最小化到托盘失败：" + e.Message);
            DisposeTray();
        }
    }

    private bool EnsureTray()
    {
        if (_tray != null) return true;
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "openhc.ico");
            _tray = new TrayIcon(icon, "OpenHC", RestoreFromTray, ExitFromTray, AppLog.Warn);
            AppLog.Info("托盘图标已添加");
            return true;
        }
        catch (Exception e)
        {
            AppLog.Warn("添加托盘图标失败：" + e.Message);
            return false;
        }
    }

    private void HideToTray()
    {
        if (!EnsureTray())
            throw new InvalidOperationException("托盘图标不可用，不能隐藏窗口");
        _hiddenToTray = true;
        AppWindow.Hide();
    }

    private void RestoreFromTray() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            _hiddenToTray = false;
            try
            {
                AppWindow.Show();
                Activate();
            }
            catch (Exception e)
            {
                AppLog.Warn("从托盘恢复窗口失败：" + e.Message);
            }
        });

    private void ExitFromTray() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            _exitRequested = true;
            DisposeTray();
            Close();
        });

    private void DisposeTray()
    {
        var tray = _tray;
        _tray = null;
        try { tray?.Dispose(); } catch (Exception e) { AppLog.Warn("关闭托盘图标失败：" + e.Message); }
    }

    // ---------------------------------------------------------------- 工具

    private void OnUi(Action action)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (_host == null) return;
                action();
            }
            catch (Exception e)
            {
                AppLog.Error("界面回调出错", e);
            }
        });
    }

    private void SetStatus(string status, string? hint, bool? progress)
    {
        StatusText.Text = status;
        if (hint != null) HintText.Text = hint;
        if (progress.HasValue)
        {
            Progress.IsActive = progress.Value;
            Progress.Visibility = progress.Value ? Visibility.Visible : Visibility.Collapsed;
        }
        if (hint != null || progress.HasValue) UpdateEmptyLayout();
    }

    private async Task ShowBluetoothPairingHelpAsync()
    {
        var address = WirelessPlatform.LocalBluetoothAddress() ?? "电脑蓝牙地址";
        await _dialogGate.WaitAsync();
        try
        {
            var dialog = new ContentDialog
            {
                Title = "检查系统蓝牙配对",
                Content = new TextBlock
                {
                    Text = $"Windows 尚未确认手机与电脑（{address}）已配对。请检查系统蓝牙设置。\n\n" +
                           "正常情况下，手机连入时电脑会自动发起系统蓝牙配对，手机弹窗点「配对」即可。" +
                           "如果这次没来得及弹，也可以在这里打开 Windows 蓝牙设置手动配对" +
                           "（手机蓝牙设置页打开，让电脑能搜到），然后重新点「无线连接」扫码。\n\n" +
                           "配对是系统蓝牙配对，不是 OpenHC 的 6 位连接码。",
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 620,
                },
                PrimaryButtonText = "打开蓝牙设置",
                CloseButtonText = "知道了",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                try
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth"));
                }
                catch (Exception e)
                {
                    AppLog.Warn("打开蓝牙设置失败：" + e.Message);
                }
            }
        }
        catch (Exception e)
        {
            AppLog.Warn("显示配对提示失败：" + e.Message);
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        await _dialogGate.WaitAsync();
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 },
                CloseButtonText = "知道了",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot,
            };
            await dialog.ShowAsync();
        }
        catch (Exception e)
        {
            AppLog.Warn($"弹窗失败（{title}）：{e.Message}");
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private void AppendLog(string line)
    {
        _uiLog.AppendLine(line);
        if (_uiLog.Length > 200_000)
            _uiLog.Remove(0, _uiLog.Length - 150_000);
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int PickPort(int preferred)
    {
        if (IsPortFree(preferred)) return preferred;
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
