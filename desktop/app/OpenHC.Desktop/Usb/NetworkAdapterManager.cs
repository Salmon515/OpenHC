using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OpenHC.Desktop.Usb;

/// <summary>
/// 发现手机切换出来的 Windows USB 网卡（UsbNcm.sys），并把车机地址配到它上面。
///
/// 手机收到 carInfo 后会重新枚举成 CDC-NCM：Windows 自带的 UsbNcm 驱动接管控制口，
/// 生成一块以太网卡。这里不需要自己解析 NCM/NTB，TCP 交给系统网络栈。
/// </summary>
internal static class NetworkAdapterManager
{
    public sealed record AdapterInfo(int InterfaceIndex, string Name, string Description, string PnpDeviceId, bool Connected);

    private static readonly string[] HuaweiVendorIds = { "VID_12D1", "VID_339B" };

    public static AdapterInfo? FindNcmAdapter(Action<string>? log = null)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, InterfaceIndex, NetConnectionID, NetConnectionStatus, NetEnabled, PNPDeviceID, Name, Description, ServiceName " +
                "FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL");
            using var results = searcher.Get();

            AdapterInfo? best = null;
            var bestScore = 0;
            foreach (ManagementObject item in results)
            {
                using (item)
                {
                    var pnp = (item["PNPDeviceID"] as string) ?? "";
                    var service = (item["ServiceName"] as string) ?? "";
                    var description = (item["Description"] as string) ?? "";
                    var name = (item["NetConnectionID"] as string) ?? "";
                    if (string.IsNullOrEmpty(name)) continue;

                    var isHuawei = HuaweiVendorIds.Any(v => pnp.Contains(v, StringComparison.OrdinalIgnoreCase));
                    var isUsbNcm = service.Equals("UsbNcm", StringComparison.OrdinalIgnoreCase) ||
                                   description.Contains("NCM", StringComparison.OrdinalIgnoreCase);
                    // 华为手机切成 NCM 后的产品号；优先认这个，避免误碰别的华为网卡/模块。
                    var isPhoneProduct = pnp.Contains("PID_107D", StringComparison.OrdinalIgnoreCase) ||
                                         pnp.Contains("PID_107E", StringComparison.OrdinalIgnoreCase) ||
                                         pnp.Contains("PID_107F", StringComparison.OrdinalIgnoreCase) ||
                                         pnp.Contains("PID_5000", StringComparison.OrdinalIgnoreCase);
                    if (!isUsbNcm && !isPhoneProduct) continue;

                    var index = Convert.ToInt32(item["InterfaceIndex"] ?? -1);
                    if (index < 0) continue;
                    var status = Convert.ToInt32(item["NetConnectionStatus"] ?? 0);
                    var enabled = Convert.ToBoolean(item["NetEnabled"] ?? false);
                    var info = new AdapterInfo(index, name, description, pnp, status == 2);

                    var score = isPhoneProduct ? 4 : (isHuawei ? 3 : 2);
                    if (info.Connected) score += 10;
                    if (enabled) score += 1;
                    if (score > bestScore)
                    {
                        best = info;
                        bestScore = score;
                    }
                }
            }
            return best;
        }
        catch (Exception e)
        {
            log?.Invoke($"查询网络适配器失败：{e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    public static AdapterInfo? WaitForAdapter(TimeSpan timeout, Action<string>? log = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            var adapter = FindNcmAdapter(log);
            if (adapter != null && adapter.Connected)
            {
                log?.Invoke($"发现 USB 网卡：{adapter.Name}（{adapter.Description}）");
                return adapter;
            }
            var state = adapter == null ? "还没有 USB 网卡" : $"USB 网卡 {adapter.Name} 尚未连接";
            if (state != last)
            {
                log?.Invoke(state);
                last = state;
            }
            Thread.Sleep(500);
        }
        return null;
    }

    /// <summary>把车机地址配到这块网卡上（静态 IP、不加默认网关、连接跃点调高）。</summary>
    public static bool ConfigureStaticIp(AdapterInfo adapter, string ip, Action<string>? log = null)
    {
        const string mask = "255.255.255.0";
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                if (ConfigureWithWmi(adapter, ip, mask, log) && VerifyAddress(adapter, ip))
                {
                    log?.Invoke($"已把 {adapter.Name} 配成 {ip}/24");
                    return true;
                }
            }
            catch (Exception e)
            {
                log?.Invoke($"WMI 配置 IP 失败（第 {attempt} 次）：{e.GetType().Name}: {e.Message}");
            }

            try
            {
                var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
                var (code, output) = Run(netsh,
                    $"interface ipv4 set address name=\"{adapter.Name}\" static {ip} {mask}", 15_000);
                log?.Invoke($"netsh 配置 IP 返回 {code}：{output.Trim()}");
                if (code == 0 && VerifyAddress(adapter, ip))
                {
                    log?.Invoke($"已把 {adapter.Name} 配成 {ip}/24（netsh）");
                    return true;
                }
            }
            catch (Exception e)
            {
                log?.Invoke($"netsh 配置 IP 失败（第 {attempt} 次）：{e.GetType().Name}: {e.Message}");
            }

            Thread.Sleep(500);
        }
        return false;
    }

    private static bool ConfigureWithWmi(AdapterInfo adapter, string ip, string mask, Action<string>? log)
    {
        using var searcher = new ManagementObjectSearcher(
            $"SELECT * FROM Win32_NetworkAdapterConfiguration WHERE InterfaceIndex = {adapter.InterfaceIndex}");
        using var results = searcher.Get();
        foreach (ManagementObject config in results)
        {
            using (config)
            {
                var args = config.GetMethodParameters("EnableStatic");
                args["IPAddress"] = new[] { ip };
                args["SubnetMask"] = new[] { mask };
                var result = config.InvokeMethod("EnableStatic", args, null);
                var code = Convert.ToUInt32(result?["ReturnValue"] ?? uint.MaxValue);
                log?.Invoke($"EnableStatic 返回 {code}");
                if (code is not (0 or 1)) continue;

                // 不要走这块网卡上网，避免抢默认路由。
                try
                {
                    var metric = config.GetMethodParameters("SetIPConnectionMetric");
                    metric["IPConnectionMetric"] = 9999;
                    config.InvokeMethod("SetIPConnectionMetric", metric, null);
                }
                catch
                {
                    // 老系统没有这个方法，不影响连接。
                }
                return true;
            }
        }
        return false;
    }

    private static bool VerifyAddress(AdapterInfo adapter, string ip)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!string.Equals(nic.Name, adapter.Name, StringComparison.OrdinalIgnoreCase)) continue;
                return nic.GetIPProperties().UnicastAddresses.Any(a =>
                    a.Address.AddressFamily == AddressFamily.InterNetwork && a.Address.ToString() == ip);
            }
        }
        catch
        {
        }
        return false;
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
