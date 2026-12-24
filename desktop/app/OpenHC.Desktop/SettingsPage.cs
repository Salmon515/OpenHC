using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenHC.Desktop.Admin;
using Windows.Storage.Pickers;

namespace OpenHC.Desktop;

public sealed class SettingsResult
{
    public required AppSettings Settings { get; init; }
    public bool ClearTrust { get; init; }
}

/// <summary>设置二级页面。用代码搭，避免再拆一个 XAML 文件。</summary>
public sealed class SettingsPage : UserControl
{
    private static readonly Regex BluetoothPattern = new("^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$");

    public event Action<SettingsResult>? Saved;
    public event Action? Cancelled;

    public SettingsPage(Window window, AppSettings current, int peerCount)
    {
        var draft = new AppSettings
        {
            IdentityPath = current.IdentityPath,
            BluetoothAddress = current.BluetoothAddress,
            LocalIp = current.LocalIp,
            ControlPort = current.ControlPort,
            Width = current.Width,
            Height = current.Height,
            Fps = current.Fps,
            Dpi = current.Dpi,
            Density = current.Density,
            Touch = current.Touch,
            Audio = current.Audio,
            AutoStart = current.AutoStart,
            MinimizeToTray = current.MinimizeToTray,
            AutoFullScreen = current.AutoFullScreen,
            LastConnectionMode = current.LastConnectionMode,
            WirelessSsid = current.WirelessSsid,
            WirelessBand = current.WirelessBand,
            WirelessPassword = current.WirelessPassword,
        };

        var panel = new StackPanel { Spacing = 14, MinWidth = 520 };

        panel.Children.Add(new TextBlock
        {
            Text = "连接参数",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
        });

        // 身份文件
        var identityBox = new TextBox
        {
            Text = draft.IdentityPath ?? "",
            PlaceholderText = "openhc-identity.json 的完整路径",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var browseButton = new Button { Content = "选择…" };
        browseButton.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker();
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                picker.FileTypeFilter.Add(".json");
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                var file = await picker.PickSingleFileAsync();
                if (file != null) identityBox.Text = file.Path;
            }
            catch (Exception e)
            {
                AppLog.Error("选择身份文件失败", e);
            }
        };
        var identityRow = new Grid { ColumnSpacing = 8 };
        identityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        identityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(identityBox, 0);
        Grid.SetColumn(browseButton, 1);
        identityRow.Children.Add(identityBox);
        identityRow.Children.Add(browseButton);
        AddField(panel, "身份文件", identityRow);
        panel.Children.Add(new TextBlock
        {
            Text = "和安卓版一样，需要你自己车机导出的 openhc-identity.json；仓库里的示例不能连真机。",
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        });

        var bluetoothBox = new TextBox { Text = draft.BluetoothAddress };
        AddField(panel, "车机蓝牙地址（有线可用合成值）", bluetoothBox);

        var ipBox = new TextBox { Text = draft.LocalIp };
        AddField(panel, "车机 IP（必须 14 个字符，如 192.168.66.150）", ipBox);

        var portBox = new NumberBox
        {
            Value = draft.ControlPort,
            Minimum = 1,
            Maximum = 65535,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            SmallChange = 1,
        };
        AddField(panel, "控制端口", portBox);

        // 分辨率
        var resolutionBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var resolutions = new (string Label, int Width, int Height)[]
        {
            ("1280 × 720（720p）", 1280, 720),
            ("1920 × 1080（1080p，推荐）", 1920, 1080),
            ("2560 × 1440（2K）", 2560, 1440),
            ("3840 × 2160（4K）", 3840, 2160),
        };
        foreach (var (label, itemWidth, itemHeight) in resolutions)
            resolutionBox.Items.Add(new ComboBoxItem { Content = label, Tag = (itemWidth, itemHeight) });
        var customItem = new ComboBoxItem { Content = "自定义…" };
        resolutionBox.Items.Add(customItem);

        var customWidthBox = new NumberBox
        {
            Header = "宽度",
            Minimum = 320,
            Maximum = 7680,
            Value = draft.Width,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            SmallChange = 2,
            Width = 160,
        };
        var customHeightBox = new NumberBox
        {
            Header = "高度",
            Minimum = 240,
            Maximum = 4320,
            Value = draft.Height,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            SmallChange = 2,
            Width = 160,
        };
        var customPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Visibility = Visibility.Collapsed,
        };
        customPanel.Children.Add(customWidthBox);
        customPanel.Children.Add(customHeightBox);

        var presetIndex = Array.FindIndex(resolutions, r => r.Width == draft.Width && r.Height == draft.Height);
        resolutionBox.SelectedIndex = presetIndex >= 0 ? presetIndex : resolutions.Length;
        customPanel.Visibility = presetIndex >= 0 ? Visibility.Collapsed : Visibility.Visible;
        resolutionBox.SelectionChanged += (_, _) =>
        {
            customPanel.Visibility = resolutionBox.SelectedIndex == resolutions.Length
                ? Visibility.Visible
                : Visibility.Collapsed;
        };
        AddField(panel, "分辨率", resolutionBox);
        panel.Children.Add(customPanel);

        var fpsBox = new NumberBox
        {
            Value = draft.Fps,
            Minimum = 1,
            Maximum = 120,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            SmallChange = 5,
        };
        AddField(panel, "帧率", fpsBox);

        var touchSwitch = new ToggleSwitch
        {
            IsOn = draft.Touch,
            Header = "允许鼠标/触摸操作手机",
            OnContent = "开",
            OffContent = "关",
        };
        panel.Children.Add(touchSwitch);

        var audioSwitch = new ToggleSwitch
        {
            IsOn = draft.Audio,
            Header = "无线连接时在电脑上播放手机声音（实验）",
            OnContent = "开",
            OffContent = "关",
        };
        panel.Children.Add(audioSwitch);

        panel.Children.Add(new TextBlock
        {
            Text = "启动与窗口",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
            Margin = new Thickness(0, 6, 0, 0),
        });
        var autoStartSwitch = new ToggleSwitch
        {
            IsOn = draft.AutoStart,
            Header = "开机自动启动",
            OnContent = "开",
            OffContent = "关",
        };
        var traySwitch = new ToggleSwitch
        {
            IsOn = draft.MinimizeToTray,
            Header = "关闭窗口时最小化到托盘",
            OnContent = "开",
            OffContent = "关",
        };
        var fullScreenSwitch = new ToggleSwitch
        {
            IsOn = draft.AutoFullScreen,
            Header = "启动时自动全屏",
            OnContent = "开",
            OffContent = "关",
        };
        panel.Children.Add(autoStartSwitch);
        panel.Children.Add(traySwitch);
        panel.Children.Add(fullScreenSwitch);

        // 无线（同一 WiFi）
        panel.Children.Add(new TextBlock
        {
            Text = "无线（同一 WiFi）",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
            Margin = new Thickness(0, 6, 0, 0),
        });
        var ssidBox = new TextBox
        {
            Text = draft.WirelessSsid,
            PlaceholderText = "留空则使用电脑当前连接的 WiFi",
        };
        AddField(panel, "WiFi 名称", ssidBox);
        var wifiPasswordBox = new PasswordBox
        {
            Password = draft.WirelessPassword,
            PlaceholderText = "WiFi 密码（手机要加入这个网络）",
        };
        AddField(panel, "WiFi 密码", wifiPasswordBox);
        var bandBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        bandBox.Items.Add(new ComboBoxItem { Content = "5 GHz（推荐）", Tag = "5" });
        bandBox.Items.Add(new ComboBoxItem { Content = "2.4 GHz", Tag = "2.4" });
        bandBox.SelectedIndex = draft.WirelessBand == "2.4" ? 1 : 0;
        AddField(panel, "WiFi 频段", bandBox);
        var bluetoothSettings = new Button
        {
            Content = "打开 Windows 蓝牙设置（配对手机）",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        bluetoothSettings.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth")); } catch { }
        };
        panel.Children.Add(bluetoothSettings);
        panel.Children.Add(new TextBlock
        {
            Text = "手机第一次连入时，如果还没和电脑做过系统蓝牙配对，电脑会自动发起配对，手机上点「配对」确认即可。" +
                   "上方的按钮是手动配对入口（系统蓝牙配对，不是 OpenHC 的 6 位连接码）。" +
                   "手机 HiCar 检测到电脑未配对时，会在认证子通道之前断开。",
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "电脑和手机连同一个 WiFi 即可；手机 USB 调试可以继续开着。电脑用网线也可以，只要手机能访问电脑的 IP。",
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        });

        // 信任库
        panel.Children.Add(new TextBlock
        {
            Text = "配对记录",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(new TextBlock { Text = $"已配对 {peerCount} 台手机。", Opacity = 0.8 });
        var clearTrust = new CheckBox { Content = "下次连接前清空所有配对记录（要重新输入连接码）" };
        panel.Children.Add(clearTrust);

        panel.Children.Add(new TextBlock
        {
            Text = "USB 驱动：第一次使用前，需要按 README 用 Zadig 把手机的 USB 接口装成 WinUSB；" +
                   "数据面由 Windows 自带的 UsbNcm 驱动接管，不需要额外安装。",
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0),
        });

        var errorText = new TextBlock
        {
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x11, 0x23)),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(errorText);

        var diagnoseButton = new Button { Content = "运行诊断…", HorizontalAlignment = HorizontalAlignment.Left };
        var diagnoseOutput = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 180,
            Visibility = Visibility.Collapsed,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 12,
        };
        diagnoseButton.Click += async (_, _) =>
        {
            try
            {
                diagnoseOutput.Text = await Task.Run(UsbDiagnostics.Run);
                diagnoseOutput.Visibility = Visibility.Visible;
            }
            catch (Exception e)
            {
                diagnoseOutput.Text = "诊断失败：" + e.Message;
                diagnoseOutput.Visibility = Visibility.Visible;
            }
        };
        panel.Children.Add(diagnoseButton);
        panel.Children.Add(diagnoseOutput);

        panel.Children.Add(new TextBlock
        {
            Text = "关于",
            Style = Application.Current.Resources["SubtitleTextBlockStyle"] as Style,
            Margin = new Thickness(0, 10, 0, 0),
        });
        var appVersion = typeof(App).Assembly.GetName().Version;
        var versionText = appVersion == null ? "0.1.0" : $"{appVersion.Major}.{appVersion.Minor}.{appVersion.Build}";
        panel.Children.Add(new TextBlock { Text = "OpenHC", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = $"版本 {versionText}", Opacity = 0.75, FontSize = 12 });
        panel.Children.Add(new HyperlinkButton
        {
            Content = "https://atomgit.com/lqsxy/OpenHC2Windows",
            NavigateUri = new Uri("https://atomgit.com/lqsxy/OpenHC2Windows"),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "GPL-3.0-only · 第三方组件见 THIRD_PARTY_NOTICES.md",
            Opacity = 0.55,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        });

        var saveButton = new Button
        {
            Content = "保存",
            Style = Application.Current.Resources["AccentButtonStyle"] as Style,
        };
        var cancelButton = new Button { Content = "取消" };

        saveButton.Click += (_, _) =>
        {
            var error = Validate(identityBox.Text.Trim(), bluetoothBox.Text.Trim(), ipBox.Text.Trim(),
                portBox.Value, fpsBox.Value, resolutionBox.SelectedItem as ComboBoxItem);
            if (error == null && resolutionBox.SelectedIndex == resolutions.Length)
            {
                var widthValue = customWidthBox.Value;
                var heightValue = customHeightBox.Value;
                if (double.IsNaN(widthValue) || double.IsNaN(heightValue) ||
                    widthValue < 320 || widthValue > 7680 || heightValue < 240 || heightValue > 4320 ||
                    (int)Math.Round(widthValue) % 2 != 0 || (int)Math.Round(heightValue) % 2 != 0)
                {
                    error = "自定义分辨率必须是 320～7680 × 240～4320 的偶数。";
                }
            }
            if (error != null)
            {
                errorText.Text = error;
                errorText.Visibility = Visibility.Visible;
                return;
            }

            int width;
            int height;
            if (resolutionBox.SelectedIndex >= 0 && resolutionBox.SelectedIndex < resolutions.Length)
            {
                var preset = resolutions[resolutionBox.SelectedIndex];
                width = preset.Width;
                height = preset.Height;
            }
            else
            {
                width = (int)Math.Round(customWidthBox.Value);
                height = (int)Math.Round(customHeightBox.Value);
            }

            draft.IdentityPath = string.IsNullOrWhiteSpace(identityBox.Text) ? null : identityBox.Text.Trim();
            draft.BluetoothAddress = bluetoothBox.Text.Trim();
            draft.LocalIp = ipBox.Text.Trim();
            draft.ControlPort = double.IsNaN(portBox.Value) ? 32400 : (int)Math.Round(portBox.Value);
            draft.Width = width;
            draft.Height = height;
            draft.Fps = double.IsNaN(fpsBox.Value) ? 60 : (int)Math.Round(fpsBox.Value);
            draft.Touch = touchSwitch.IsOn;
            draft.Audio = audioSwitch.IsOn;
            draft.AutoStart = autoStartSwitch.IsOn;
            draft.MinimizeToTray = traySwitch.IsOn;
            draft.AutoFullScreen = fullScreenSwitch.IsOn;
            draft.WirelessSsid = ssidBox.Text.Trim();
            draft.WirelessPassword = wifiPasswordBox.Password;
            draft.WirelessBand = (bandBox.SelectedItem as ComboBoxItem)?.Tag as string == "2.4" ? "2.4" : "5";
            Saved?.Invoke(new SettingsResult { Settings = draft, ClearTrust = clearTrust.IsChecked == true });
        };
        cancelButton.Click += (_, _) => Cancelled?.Invoke();

        var backButton = new Button { Content = "← 返回", VerticalAlignment = VerticalAlignment.Center };
        backButton.Click += (_, _) => Cancelled?.Invoke();
        var title = new TextBlock
        {
            Text = "设置",
            FontSize = 24,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new Grid
        {
            Padding = new Thickness(24, 12, 24, 8),
            ColumnSpacing = 12,
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(backButton, 0);
        Grid.SetColumn(title, 1);
        header.Children.Add(backButton);
        header.Children.Add(title);

        panel.MaxWidth = 760;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        var body = new Grid
        {
            Padding = new Thickness(24, 4, 24, 16),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        body.Children.Add(panel);
        var scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(24, 8, 24, 16),
        };
        footer.Children.Add(cancelButton);
        footer.Children.Add(saveButton);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    private static string? Validate(string identity, string bluetooth, string ip, double port, double fps, ComboBoxItem? resolution)
    {
        if (identity.Length > 0 && !File.Exists(identity))
            return "身份文件不存在：" + identity;
        if (bluetooth.Length > 0 && !BluetoothPattern.IsMatch(bluetooth))
            return "蓝牙地址格式应为 AA:BB:CC:DD:EE:FF（留空也可以）。";
        if (ip.Length != 14 || !IsIpv4(ip))
            return "车机 IP 必须是 14 个字符的合法 IPv4，例如 192.168.66.150。";
        if (double.IsNaN(port) || port < 1 || port > 65535)
            return "控制端口必须在 1～65535 之间。";
        if (double.IsNaN(fps) || fps < 1 || fps > 120)
            return "帧率必须在 1～120 之间。";
        if (resolution == null)
            return "请选择画布分辨率。";
        return null;
    }

    private static bool IsIpv4(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        return parts.All(p => p.Length is >= 1 and <= 3 && p.All(char.IsAsciiDigit) &&
                              (p.Length == 1 || p[0] != '0') && int.TryParse(p, out var n) && n is >= 0 and <= 255);
    }

    private static void AddField(Panel panel, string label, UIElement control)
    {
        panel.Children.Add(new TextBlock { Text = label, Opacity = 0.8, FontSize = 12 });
        panel.Children.Add(control);
    }
}
