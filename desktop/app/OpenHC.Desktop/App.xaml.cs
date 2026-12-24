using Microsoft.UI.Xaml;
using OpenHC.Desktop.Admin;

namespace OpenHC.Desktop;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // USB carInfo / 网卡 IP 这些需要管理员权限的操作，用 runas 启动自身再跑一次。
        // 管理员实例不建窗口，做完写结果文件就退出。
        var commandLine = Environment.GetCommandLineArgs();
        if (commandLine.Contains(AdminTasks.TaskArgument))
        {
            var code = AdminTasks.Run(commandLine) ? 0 : 1;
            Environment.Exit(code);
            return;
        }

        // 不开窗口的 USB 诊断，结果写到 %LOCALAPPDATA%\OpenHC\logs\diagnostics.txt。
        if (commandLine.Contains("--diagnose"))
        {
            var text = UsbDiagnostics.Run();
            var path = Path.Combine(AppPaths.LogDir, "diagnostics.txt");
            Directory.CreateDirectory(AppPaths.LogDir);
            File.WriteAllText(path, text);
            Environment.Exit(0);
            return;
        }

        var window = new MainWindow();
        _window = window;

        var autoStart = commandLine.Contains("--autostart");
        if (autoStart && window.SettingsMinimizeToTray)
            window.StartHiddenToTray();
        else
            window.Activate();

        // 开发/自测用：--wireless 直接开始无线配对（不弹防火墙 UAC）；--seconds N 到时自动关窗。
        if (commandLine.Contains("--wireless"))
        {
            window.StartWirelessForTest();
            if (int.TryParse(GetArg(commandLine, "--seconds"), out var seconds) && seconds > 0)
                ScheduleClose(window, seconds);
        }
        else
        {
            if (!(autoStart && window.SettingsMinimizeToTray))
                window.ApplyStartupWindowOptions();
            window.StartAutoConnect();
        }
    }

    private static void ScheduleClose(Window window, int seconds)
    {
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ =>
            window.DispatcherQueue.TryEnqueue(() => window.Close()));
    }

    private static string? GetArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return args[i][(name.Length + 1)..];
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
        }
        return null;
    }
}
