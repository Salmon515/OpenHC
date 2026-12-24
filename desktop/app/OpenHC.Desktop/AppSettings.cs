using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenHC.Desktop;

/// <summary>窗口设置，存 %LOCALAPPDATA%\OpenHC\settings.json。</summary>
public sealed class AppSettings
{
    public string? IdentityPath { get; set; }

    /// <summary>有线可以用合成地址，但换了它手机会当成另一台车。</summary>
    public string BluetoothAddress { get; set; } = "02:12:34:56:78:9A";

    /// <summary>车机在 USB 网卡上的地址，必须正好 14 个字符。</summary>
    public string LocalIp { get; set; } = "192.168.66.150";

    public int ControlPort { get; set; } = 32400;

    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 60;
    public int Dpi { get; set; } = 160;
    public double Density { get; set; } = 1.0;
    public bool Touch { get; set; } = true;

    /// <summary>无线连接时在电脑上播放手机声音（目前按 PCM 声明）。</summary>
    public bool Audio { get; set; } = true;

    /// <summary>无线连接时把电脑麦克风交给手机。</summary>
    public bool Mic { get; set; } = true;

    // ---------------------------------------------------------------- 启动与窗口

    public bool AutoStart { get; set; }
    public bool MinimizeToTray { get; set; }
    public bool AutoFullScreen { get; set; }

    /// <summary>上次成功进入投屏的连接方式："wireless" / "wired"；空表示不自动连接。</summary>
    public string LastConnectionMode { get; set; } = "";

    // ---------------------------------------------------------------- 无线（同一局域网）

    /// <summary>电脑和手机共用的 WiFi 名称；留空则用电脑当前连接的 WiFi。</summary>
    public string WirelessSsid { get; set; } = "";

    /// <summary>"5" 或 "2.4"。</summary>
    public string WirelessBand { get; set; } = "5";

    /// <summary>明文只在内存里；落盘用下面的 DPAPI 字段。</summary>
    [JsonIgnore]
    public string WirelessPassword { get; set; } = "";

    public string WirelessPasswordProtected { get; set; } = "";

    public static string DefaultPath => Path.Combine(AppPaths.DataDir, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return CreateDefault();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? CreateDefault();
            settings.Normalize();
            settings.WirelessPassword = Unprotect(settings.WirelessPasswordProtected);
            if (string.IsNullOrWhiteSpace(settings.IdentityPath) || !File.Exists(settings.IdentityPath))
            {
                var fallback = FindDefaultIdentity();
                if (fallback != null) settings.IdentityPath = fallback;
            }
            return settings;
        }
        catch
        {
            return CreateDefault();
        }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(AppPaths.DataDir);
        WirelessPasswordProtected = Protect(WirelessPassword);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private static AppSettings CreateDefault()
    {
        return new AppSettings { IdentityPath = FindDefaultIdentity() };
    }

    /// <summary>先找程序旁边，再找 %LOCALAPPDATA%\OpenHC；用户可以在设置里换成别的文件。</summary>
    private static string? FindDefaultIdentity()
    {
        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "openhc-identity.json"),
                     Path.Combine(AppPaths.DataDir, "openhc-identity.json"),
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void Normalize()
    {
        if (string.IsNullOrWhiteSpace(BluetoothAddress)) BluetoothAddress = "02:12:34:56:78:9A";
        if (string.IsNullOrWhiteSpace(LocalIp) || LocalIp.Length != 14) LocalIp = "192.168.66.150";
        if (ControlPort is < 1 or > 65535) ControlPort = 32400;
        if (Width <= 0 || Height <= 0) { Width = 1920; Height = 1080; }
        if (Fps is < 1 or > 120) Fps = 60;
        if (Dpi <= 0) Dpi = 160;
        if (Density <= 0) Density = 1.0;
        WirelessSsid = WirelessSsid.Trim();
        if (WirelessBand is not ("5" or "2.4")) WirelessBand = "5";
        if (LastConnectionMode is not ("wireless" or "wired")) LastConnectionMode = "";
    }

    private static readonly byte[] WifiEntropy = "OpenHC.Desktop.Wifi.v1"u8.ToArray();

    private static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        try
        {
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), WifiEntropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }
        catch
        {
            return "";
        }
    }

    private static string Unprotect(string encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(encoded), WifiEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return "";
        }
    }
}

public static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenHC");

    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string TrustFile => Path.Combine(DataDir, "trust.bin");
}
