using System.Diagnostics;

namespace OpenHC.Desktop.Admin;

/// <summary>给主程序放行入站连接（手机要连控制端口、音频端口等）。</summary>
internal static class FirewallManager
{
    private const string RuleName = "OpenHC Desktop";

    public static bool EnsureProgramRule(string exePath, Action<string>? log = null)
    {
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        try
        {
            // 先删旧规则（换过安装路径时旧规则会指向别处），再按当前 exe 加一条。
            Run(netsh, $"advfirewall firewall delete rule name=\"{RuleName}\"", 15_000);
            var (code, output) = Run(netsh,
                $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exePath}\" enable=yes profile=any",
                15_000);
            log?.Invoke($"防火墙规则：返回 {code} {output.Trim()}");
            return code == 0;
        }
        catch (Exception e)
        {
            log?.Invoke($"添加防火墙规则失败：{e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    private static (int Code, string Output) Run(string file, string arguments, int timeoutMs)
    {
        var info = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("进程启动失败");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(); } catch { }
            return (-1, "超时");
        }
        return (process.ExitCode, output);
    }
}
