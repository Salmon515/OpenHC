using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using OpenHC.Desktop.Usb;

namespace OpenHC.Desktop.Admin;

public sealed record AdminResult(bool Ok, string Message, bool CarInfoSent = false);

/// <summary>
/// 需要管理员权限的准备工作：放行防火墙、发 carInfo、等 Windows 的 UsbNcm 网卡出现并配 IP。
/// 主程序用 runas 启动自身（带 --admin-task 参数），管理员实例做完写结果 JSON 就退出。
/// </summary>
internal static class AdminTasks
{
    public const string TaskArgument = "--admin-task";

    public static bool Run(string[] commandLine)
    {
        var resultPath = GetArg(commandLine, "--result");
        var logPath = Path.Combine(AppPaths.LogDir, $"admin-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch
            {
            }
        }

        AdminResult result;
        try
        {
            var task = GetArg(commandLine, "--admin-task");
            if (string.Equals(task, "firewall", StringComparison.OrdinalIgnoreCase))
            {
                var exe = Environment.ProcessPath;
                result = exe == null
                    ? new AdminResult(false, "取不到程序路径，无法添加防火墙规则。")
                    : FirewallManager.EnsureProgramRule(exe, Log)
                        ? new AdminResult(true, "防火墙规则已添加。")
                        : new AdminResult(false, "添加防火墙规则失败（详见管理员日志）。");
            }
            else
            {
                var carInfoPath = GetArg(commandLine, "--carinfo");
                var ip = GetArg(commandLine, "--ip") ?? "192.168.66.150";
                if (carInfoPath == null || !File.Exists(carInfoPath))
                {
                    result = new AdminResult(false, "缺少 carInfo 文件，无法发送。");
                }
                else
                {
                    result = Prepare(File.ReadAllBytes(carInfoPath), ip, Log);
                }
            }
        }
        catch (Exception e)
        {
            Log($"管理员任务异常：{e}");
            result = new AdminResult(false, $"管理员任务异常：{e.GetType().Name}: {e.Message}");
        }

        Log($"结果：{(result.Ok ? "成功" : "失败")} {result.Message}");
        WriteResult(resultPath, result);
        return result.Ok;
    }

    private static AdminResult Prepare(byte[] carInfo, string localIp, Action<string> log)
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            // 失败也继续：可能是组策略/第三方防火墙，网卡配置更重要。
            if (!FirewallManager.EnsureProgramRule(exe, log))
                log("警告：防火墙规则没有加成功，手机可能连不上控制端口。");
        }

        var existing = NetworkAdapterManager.FindNcmAdapter(log);
        if (existing is { Connected: true })
        {
            log($"已经有 USB 网卡 {existing.Name}，不再重复发 carInfo");
            if (!NetworkAdapterManager.ConfigureStaticIp(existing, localIp, log))
                return new AdminResult(false, $"找到 USB 网卡 {existing.Name}，但配置 IP {localIp} 失败。");
            return new AdminResult(true,
                $"USB 网卡已就绪：{existing.Name} → {localIp}/24。如果这次手机没有自动连上，请拔插一次手机。");
        }

        log($"准备发送 carInfo（{carInfo.Length} 字节）");
        var send = CarInfoSender.Send(carInfo, log);
        if (!send.Ok) return new AdminResult(false, send.Message);

        log("carInfo 已发送，等 Windows 的 UsbNcm 网卡出现…");
        var adapter = NetworkAdapterManager.WaitForAdapter(TimeSpan.FromSeconds(30), log);
        if (adapter == null)
        {
            return new AdminResult(false,
                "carInfo 已发送，但 30 秒内没看到 Windows 的 USB 网卡（UsbNcm）。\n" +
                "请检查：\n" +
                "1. 手机屏幕上有没有弹出「连接」确认，有的话点连接；\n" +
                "2. 设备管理器里有没有黄叹号的 NCM 设备（说明 UsbNcm 驱动没匹配上）；\n" +
                "3. 如果给整个手机装的是 WinUSB（而不是单个接口），Windows 就不会再给 NCM 装 UsbNcm，见 README 的驱动说明。\n" +
                "如果 carInfo 已经发出，请拔下手机，等 5 秒再插，重新连接。",
                CarInfoSent: true);
        }

        if (!NetworkAdapterManager.ConfigureStaticIp(adapter, localIp, log))
            return new AdminResult(false, $"找到 USB 网卡 {adapter.Name}，但配置 IP {localIp} 失败（详见管理员日志）。",
                CarInfoSent: true);

        return new AdminResult(true, $"USB 网卡已就绪：{adapter.Name} → {localIp}/24", CarInfoSent: true);
    }

    /// <summary>
    /// 主程序调用：只加防火墙规则（无线连接用）。runas 启动自身的管理员实例，等它完成并读结果。
    /// </summary>
    public static async Task<AdminResult> EnsureFirewallAsync(
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return new AdminResult(false, "取不到当前程序路径，无法启动管理员任务。");

        var tempDir = Path.Combine(Path.GetTempPath(), "OpenHC");
        Directory.CreateDirectory(tempDir);
        var resultPath = Path.Combine(tempDir, $"admin-result-{Guid.NewGuid():N}.json");
        try
        {
            var arguments = $"{TaskArgument} firewall --result {Quote(resultPath)}";
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                return new AdminResult(false, "已取消管理员授权（UAC），手机可能连不上控制端口。");
            }
            catch (Exception e)
            {
                return new AdminResult(false, $"启动管理员任务失败：{e.GetType().Name}: {e.Message}");
            }
            if (process == null) return new AdminResult(false, "管理员任务没有启动。");

            using (process)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    return new AdminResult(false, "管理员任务 30 秒没有完成。");
                }
            }

            if (!File.Exists(resultPath))
                return new AdminResult(false, "管理员任务没有留下结果文件。");

            var json = await File.ReadAllTextAsync(resultPath, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var ok = document.RootElement.TryGetProperty("ok", out var okElement) && okElement.GetBoolean();
            var message = document.RootElement.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString() ?? ""
                : "";
            log($"防火墙任务：{(ok ? "成功" : "失败")} {message}");
            return new AdminResult(ok, message);
        }
        catch (Exception e)
        {
            return new AdminResult(false, $"防火墙任务出错：{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { File.Delete(resultPath); } catch { }
        }
    }

    /// <summary>
    /// 主程序调用：把 carInfo 写到临时文件，runas 启动自身的管理员实例，等它完成并读结果。
    /// </summary>
    public static async Task<AdminResult> PrepareConnectionAsync(
        byte[] carInfo,
        string localIp,
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return new AdminResult(false, "取不到当前程序路径，无法启动管理员任务。");

        var tempDir = Path.Combine(Path.GetTempPath(), "OpenHC");
        Directory.CreateDirectory(tempDir);
        var carInfoPath = Path.Combine(tempDir, $"carinfo-{Guid.NewGuid():N}.bin");
        var resultPath = Path.Combine(tempDir, $"admin-result-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllBytesAsync(carInfoPath, carInfo, cancellationToken);

            var arguments =
                $"{TaskArgument} prepare --carinfo {Quote(carInfoPath)} --ip {Quote(localIp)} --result {Quote(resultPath)}";
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                return new AdminResult(false,
                    "已取消管理员授权（UAC）。发送 carInfo、配置 USB 网卡需要管理员权限，请重试并点「是」。");
            }
            catch (Exception e)
            {
                return new AdminResult(false, $"启动管理员任务失败：{e.GetType().Name}: {e.Message}");
            }
            if (process == null) return new AdminResult(false, "管理员任务没有启动。");

            using (process)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    return new AdminResult(false,
                        "管理员任务 90 秒没有完成。它可能还在配置，稍等后看手机是否连上；否则拔插手机重试。");
                }
            }

            if (!File.Exists(resultPath))
                return new AdminResult(false, "管理员任务没有留下结果文件（可能启动失败或被杀掉了）。");

            var json = await File.ReadAllTextAsync(resultPath, cancellationToken);
            using var document = JsonDocument.Parse(json);
            var ok = document.RootElement.TryGetProperty("ok", out var okElement) && okElement.GetBoolean();
            var message = document.RootElement.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString() ?? ""
                : "";
            var carInfoSent = document.RootElement.TryGetProperty("carInfoSent", out var sentElement) &&
                              sentElement.GetBoolean();
            log($"管理员任务：{(ok ? "成功" : "失败")} {message}");
            return new AdminResult(ok, message, carInfoSent);
        }
        catch (Exception e)
        {
            return new AdminResult(false, $"管理员任务出错：{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { File.Delete(carInfoPath); } catch { }
            try { File.Delete(resultPath); } catch { }
        }
    }

    private static void WriteResult(string? path, AdminResult result)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                ok = result.Ok,
                message = result.Message,
                carInfoSent = result.CarInfoSent,
            }));
        }
        catch
        {
        }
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

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
