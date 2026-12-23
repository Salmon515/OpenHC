namespace OpenHC.Core;

/// <summary>桌面版一次有线连接的参数。</summary>
public sealed class SessionOptions
{
    /// <summary>与安卓版相同格式的 openhc-identity.json 内容。</summary>
    public required string IdentityJson { get; init; }

    /// <summary>车机蓝牙地址。有线连接可以用合成值，但换了它手机会当成另一台车。</summary>
    public string BluetoothAddress { get; init; } = "02:12:34:56:78:9A";

    /// <summary>车机在 USB 网卡上的地址；必须正好 14 个字符。</summary>
    public string LocalIp { get; init; } = "192.168.66.150";

    /// <summary>控制监听端口，与 carInfo 里的一致。</summary>
    public int ControlPort { get; init; } = 32400;

    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public int Fps { get; init; } = 60;
    public int Dpi { get; init; } = 160;
    public double Density { get; init; } = 1.0;

    /// <summary>关键帧间隔；0 表示不声明。</summary>
    public int Gop { get; init; }

    /// <summary>目标码率 bit/s；0 表示不声明。</summary>
    public int Bitrate { get; init; }

    public bool Touch { get; init; } = true;
    public bool KeyInput { get; init; } = true;
    public bool MediaKeyInput { get; init; }

    /// <summary>信任库文件（DPAPI 加密）。目录不存在会自动创建。</summary>
    public required string TrustFile { get; init; }
}
