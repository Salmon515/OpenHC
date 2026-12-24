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

                var bssid = "";
                var band = "";
                var channel = 0;
                if (string.Equals(ssid, current.Ssid, StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(current.Bssid))
                {
                    bssid = current.Bssid;
                    band = current.Band;
                    channel = current.Channel;
                }

                // 电脑走网线时 wlan show interfaces 读不到 WiFi，但手机还在这个 WiFi 上。
                // 扫描一次可见网络，拿到这台手机所用 AP 的真实 BSSID/信道，避免给手机一个假信道。
                if (string.IsNullOrEmpty(bssid) || channel == 0)
                {
                    _log($"WiFi：当前接口 ssid={current.Ssid} bssid={current.Bssid} 信道={current.Channel}，尝试扫描");
                    var scanned = QueryWifiScan(ssid, _log);
                    if (scanned is { } hit)
                    {
                        bssid = hit.Bssid;
                        band = hit.Band;
                        channel = hit.Channel;
                        _log($"WiFi：电脑当前没有连接 WiFi，扫描到「{ssid}」BSSID={bssid} 信道={channel}");
                    }
                }
                if (string.IsNullOrEmpty(bssid)) bssid = "02:00:00:00:00:00";
                if (string.IsNullOrWhiteSpace(band))
                    band = string.IsNullOrWhiteSpace(_settings.Band) ? "5" : _settings.Band;

                var frequency = Frequency(band, channel);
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
            var output = RunNetsh("wlan show interfaces");
            if (string.IsNullOrEmpty(output)) return ("", "", "", 0);

            var ssid = Regex.Match(output, @"(?im)^\s*SSID\s*:\s*(.+?)\s*$").Groups[1].Value.Trim();
            var bssid = Regex.Match(output, @"(?im)^\s*(?:AP\s+)?BSSID\s*:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})")
                .Groups[1].Value.ToUpperInvariant();
            var bandMatch = Regex.Match(output, @"(?i)\b(2\.4|5)\s*GHz\b");
            var band = bandMatch.Success ? bandMatch.Groups[1].Value : "";
            var channelMatch = Regex.Match(output, @"(?im)^\s*(?:Channel|信道|通道|频道)\s*:\s*(\d+)");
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

    /// <summary>
    /// 电脑没有连 WiFi（例如走网线）时，扫描可见 AP，按 SSID 找真实 BSSID 和信道。
    /// 只依赖扫描结果，不改变电脑当前网络。
    /// </summary>
    private static (string Bssid, string Band, int Channel)? QueryWifiScan(string targetSsid, Action<string>? log)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var result = QueryWifiScanOnce(targetSsid, log);
            if (result != null) return result;
            if (attempt < 2) Thread.Sleep(800);
        }
        return null;
    }

    private static (string Bssid, string Band, int Channel)? QueryWifiScanOnce(string targetSsid, Action<string>? log)
    {
        try
        {
            var output = RunNetsh("wlan show networks mode=bssid");
            var targetCount = string.IsNullOrEmpty(output)
                ? 0
                : Regex.Matches(output, @"(?im)^\s*SSID\s+\d+\s*:\s*" + Regex.Escape(targetSsid) + @"\s*$").Count;
            log?.Invoke($"WiFi：扫描输出 {output.Length} 字符，匹配 SSID {targetCount} 条");
            if (string.IsNullOrEmpty(output)) return null;

            var candidates = new List<(string Bssid, string Band, int Channel, int Signal)>();
            var inTarget = false;
            string? bssid = null;
            var band = "";
            var channel = 0;
            var signal = 0;
            var bandSeen = false;

            void Flush()
            {
                if (bssid != null && channel > 0)
                    candidates.Add((bssid, band, channel, signal));
                bssid = null;
                band = "";
                channel = 0;
                signal = 0;
                bandSeen = false;
            }

            foreach (var raw in output.Replace("\r", "").Split('\n'))
            {
                var line = raw.TrimEnd();
                var ssidMatch = Regex.Match(line, @"^\s*SSID\s+\d+\s*:\s*(.*?)\s*$", RegexOptions.IgnoreCase);
                if (ssidMatch.Success)
                {
                    Flush();
                    inTarget = string.Equals(ssidMatch.Groups[1].Value.Trim(), targetSsid, StringComparison.Ordinal);
                    continue;
                }
                if (!inTarget) continue;

                var bssidMatch = Regex.Match(
                    line, @"^\s*BSSID\s+\d+\s*:\s*([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})",
                    RegexOptions.IgnoreCase);
                if (bssidMatch.Success)
                {
                    Flush();
                    bssid = bssidMatch.Groups[1].Value.ToUpperInvariant();
                    continue;
                }

                var bandMatch = Regex.Match(line, @"\b(2\.4|5)\s*GHz\b", RegexOptions.IgnoreCase);
                if (bandMatch.Success)
                {
                    band = bandMatch.Groups[1].Value;
                    bandSeen = true;
                }

                var channelMatch = Regex.Match(
                    line, @"^\s*(?:Channel|信道|通道|频道)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                if (channelMatch.Success && int.TryParse(channelMatch.Groups[1].Value, out var parsedChannel))
                    channel = parsedChannel;
                else if (bandSeen && channel == 0)
                {
                    // 部分机器的 netsh 本地化标签会乱码，但“5 GHz”后面的那一行仍是信道数字。
                    var numeric = Regex.Match(line, @":\s*(\d{1,3})\s*$");
                    if (numeric.Success && int.TryParse(numeric.Groups[1].Value, out var parsedFallback) &&
                        parsedFallback is >= 1 and <= 196)
                        channel = parsedFallback;
                }

                var signalMatch = Regex.Match(line, @"^\s*(?:Signal|信号)\s*:\s*(\d+)%", RegexOptions.IgnoreCase);
                if (signalMatch.Success && int.TryParse(signalMatch.Groups[1].Value, out var parsedSignal))
                    signal = parsedSignal;
            }
            Flush();

            log?.Invoke($"WiFi：扫描到 {candidates.Count} 个「{targetSsid}」的 BSSID");
            if (candidates.Count == 0) return null;
            var best = candidates.OrderByDescending(c => c.Signal).First();
            var bestBand = string.IsNullOrWhiteSpace(best.Band)
                ? (best.Channel > 14 ? "5" : "2.4")
                : best.Band;
            return (best.Bssid, bestBand, best.Channel);
        }
        catch (Exception e)
        {
            log?.Invoke("WiFi：扫描失败：" + e.Message);
            return null;
        }
    }

    private static string RunNetsh(string arguments)
    {
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        var info = new ProcessStartInfo(netsh, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
        };
        using var process = Process.Start(info);
        if (process == null) return "";
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        if (!process.WaitForExit(5000))
        {
            try { process.Kill(); } catch { }
        }
        return output;
    }
}
