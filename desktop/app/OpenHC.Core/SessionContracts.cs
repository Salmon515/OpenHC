namespace OpenHC.Core;

/// <summary>有线/无线会话共用的界面接口。</summary>
public interface ISessionHost
{
    event Action<string>? Log;
    event Action<int>? ControlListening; // 只有有线会触发
    event Action<string>? PhoneConnected;
    event Action<bool>? HandshakeCompleted;
    event Action<string>? AuthStarted;
    event Action<string>? PinCode;
    event Action<string>? Authenticated;
    event Action<string>? DeviceSessionReady;
    event Action<int>? ProjectionRequested;
    event Action<int, int, int, bool, bool>? VideoNegotiated;
    event Action? PlayAccepted;
    event Action? VideoStarted;
    event Action? ProjectionPaused;
    event Action<string, string>? Diagnostic;
    event Action<string>? Ended;
    event Action<byte[], long, bool>? VideoFrame;

    /// <summary>有线连接用的 91 字节 carInfo；无线为 null。</summary>
    byte[]? CarInfo { get; }

    void Start();
    void Stop();
    void Close();
    int PeerCount { get; }
    bool ClearTrust();
    void SetViewport(int viewWidth, int viewHeight, int videoWidth, int videoHeight);
    void PointerDown(int pointerId, float x, float y);
    void PointerMove(int[] ids, float[] xs, float[] ys);
    void PointerUp(int pointerId, float x, float y);
    void PointerCancel();
    void KeyDown(int keyCode, long metaState);
    void KeyUp(int keyCode, long metaState);
}

/// <summary>
/// 无线连接要平台层做的蓝牙/WiFi 动作。实现在应用里，结果通过事件交回。
/// 方法在协议线程上调用，必须立刻返回（实际工作放到自己的线程/任务里）。
/// </summary>
public interface IWirelessPlatform
{
    event Action<string>? Log;
    event Action<int, int>? RfcommListening;              // id, 通道号
    event Action<int, string>? RfcommAccepted;            // acceptId, 手机蓝牙地址
    event Action<int, byte[]>? RfcommData;                // acceptId, 数据副本
    event Action<int>? RfcommConnected;                   // 主动回连连上了
    event Action<int>? RfcommClosed;
    event Action<int, string>? RfcommError;
    event Action<int, string, string, string, string, int>? WifiReady; // id, ip, ssid, bssid, password, MHz
    event Action<int, string>? WifiError;
    event Action<int>? WifiClosed;

    void ListenRfcomm(int id, string uuid, int acceptId, bool needChannelNumber, string serviceName);
    void ConnectRfcomm(int id, string address, string uuid, int channel);
    void WriteRfcomm(int id, byte[] data);
    void CloseRfcomm(int id);
    void StartBleDiscovery(string serviceUuid, byte[] serviceData);
    void StopBleDiscovery();
    void StartWifi(int id);
    void StopWifi(int id);
}

/// <summary>无线会话参数。蓝牙地址必须是电脑蓝牙适配器的真实公共地址。</summary>
public sealed class WirelessOptions
{
    public required string IdentityJson { get; init; }
    public required string BluetoothAddress { get; init; }
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public int Fps { get; init; } = 60;
    public int Dpi { get; init; } = 160;
    public double Density { get; init; } = 1.0;
    public int Gop { get; init; }
    public int Bitrate { get; init; }
    public bool Touch { get; init; } = true;
    public bool KeyInput { get; init; } = true;
    public bool MediaKeyInput { get; init; }
    public bool Audio { get; init; } = true;
    public bool Mic { get; init; }
    public required string TrustFile { get; init; }
}
