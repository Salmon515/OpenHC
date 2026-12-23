using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenHC.Desktop.Wireless;

/// <summary>无线 WiFi 阶段用的网络参数。密码不落日志。</summary>
public sealed class WirelessNetworkSettings
{
    public string Ssid { get; init; } = "";

    public string Password { get; init; } = "";

    /// <summary>"5" 或 "2.4"；读不到实际信道时用它推频率。</summary>
    public string Band { get; init; } = "5";
}

/// <summary>
/// “同一局域网”模式：电脑和手机连同一个 WiFi（电脑用网线也行）。
/// 不创建热点，只把当前网络的 SSID/BSSID/频率和电脑的 IPv4 交给协议层；
/// 手机拿到连接串后加入该网络，再连电脑的 IP。
/// </summary>
internal sealed class WifiNetworkManager
{
    private readonly WirelessNetworkSettings _settings;
    private readonly Action<int, string, string, string, string, int> _ready;
    private readonly Action<int, string> _error;
    private readonly Action<string> _log;

    static WifiNetworkManager()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public WifiNetworkManager(
        WirelessNetworkSettings settings,
        Action<int, string, string, string, string, int> ready,
        Action<int, string> error,
        Action<string> log)
    {
        _settings = settings;
        _ready = ready;
        _error = error;
        _log = log;
    }

    public void Start(int id)
    {
        _ = Task.Run(() =>
        {
            try
            {
                _log("WiFi：读取当前网络信息…");
                var current = QueryCurrentWifi();
                var ssid = string.IsNullOrWhiteSpace(_settings.Ssid) ? current.Ssid : _settings.Ssid.Trim();
                if (string.IsNullOrWhiteSpace(ssid))
                {
                    _error(id, "请先在设置里填写电脑和手机共用的 WiFi 名称。");
                    return;
                }

                var bssid = string.Equals(ssid, current.Ssid, StringComparison.Ordinal) &&
                            !string.IsNullOrEmpty(current.Bssid)
                    ? current.Bssid
                    : "02:00:00:00:00:00";
                var band = string.IsNullOrWhiteSpace(_settings.Band)
                    ? (string.IsNullOrEmpty(current.Band) ? "5" : current.Band)
                    : _settings.Band;
                var frequency = Frequency(band, current.Channel);
                var localIp = FindLocalIpv4();
                if (localIp == null)
                {
                    _error(id, "找不到电脑的 IPv4 地址（检查 WiFi/网络连接）。");
                    return;
                }

                _log($"WiFi：ip={localIp} ssid={ssid} bssid={bssid} 频率={frequency}MHz，密码不写日志");
                _ready(id, localIp, ssid, bssid, _settings.Password ?? "", frequency);
            }
            catch (Exception e)
            {
                _log("WiFi：准备失败：" + e.Message);
                _error(id, "准备 WiFi 信息失败：" + e.Message);
            }
        });
    }

    /// <summary>现有 WiFi 不归我们关，保持连接。</summary>
    public void Stop(int id)
    {
    }

    /// <summary>诊断用：只读当前 WiFi 的名称/BSSID/频段/信道/电脑 IP，不包含密码。</summary>
    public static string DescribeCurrent()
    {
        var current = QueryCurrentWifi();
        var band = string.IsNullOrEmpty(current.Band) ? "5" : current.Band;
        var frequency = Frequency(band, current.Channel);
        return $"SSID={current.Ssid} BSSID={current.Bssid} 频段={band}GHz 信道={current.Channel} " +
               $"频率={frequency}MHz 电脑IP={FindLocalIpv4() ?? "无"}";
    }

    private static int Frequency(string band, int channel)
    {
        var is24 = band.StartsWith("2", StringComparison.Ordinal);
        if (channel > 0) return is24 ? 2407 + 5 * channel : 5000 + 5 * channel;
        return is24 ? 2437 : 5745;
    }

    private static string? FindLocalIpv4()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToList();
            var ordered = candidates
                .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                .ThenBy(n => n.Name);
            foreach (var nic in ordered)
            {
                var address = nic.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (address != null) return address.Address.ToString();
            }
        }
        catch
        {
        }
        return null;
    }

    private static (string Ssid, string Bssid, string Band, int Channel) QueryCurrentWifi()
    {
        try
        {
            var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
            var info = new ProcessStartInfo(netsh, "wlan show interfaces")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            };
            using var process = Process.Start(info);
            if (process == null) return ("", "", "", 0);
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(); } catch { }
            }

            var ssid = Regex.Match(output, @"(?im)^\s*SSID\s*:\s*(.+?)\s*$").Groups[1].Value.Trim();
            var bssid = Regex.Match(output, @"(?im)^\s*(?:AP\s+)?BSSID\s*:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})")
                .Groups[1].Value.ToUpperInvariant();
            var bandMatch = Regex.Match(output, @"(?i)\b(2\.4|5)\s*GHz\b");
            var band = bandMatch.Success ? bandMatch.Groups[1].Value : "";
            var channelMatch = Regex.Match(output, @"(?im)^\s*(?:Channel|信道|通道)\s*:\s*(\d+)");
            var channel = channelMatch.Success && int.TryParse(channelMatch.Groups[1].Value, out var c) ? c : 0;
            if (channel == 0)
            {
                // netsh 的部分本地化标签在非中文代码页下会乱码；按“5 GHz 后面那行的数字”兜底。
                var lines = output.Replace("\r", "").Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!Regex.IsMatch(lines[i], @"\b(2\.4|5)\s*GHz\b", RegexOptions.IgnoreCase)) continue;
                    for (var j = i + 1; j < Math.Min(i + 4, lines.Length); j++)
                    {
                        var match = Regex.Match(lines[j], @":\s*(\d{1,3})\s*$");
                        if (match.Success && int.TryParse(match.Groups[1].Value, out var value) && value is >= 1 and <= 196)
                        {
                            channel = value;
                            break;
                        }
                    }
                    break;
                }
            }
            return (ssid, bssid, band, channel);
        }
        catch
        {
            return ("", "", "", 0);
        }
    }
}
