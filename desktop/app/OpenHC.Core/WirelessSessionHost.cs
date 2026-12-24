using io.github.gcbond.openhc.desktop.bridge;

namespace OpenHC.Core;

/// <summary>
/// 无线会话的 C# 门面：把 Kotlin 的 WirelessReceiverSession 接到平台层的蓝牙/WiFi 实现上。
/// 公共事件与有线同名，界面可以共用；额外有 PairingReady（二维码+连接码）和 WirelessStatus。
/// </summary>
public sealed class WirelessSessionHost : ISessionHost, DesktopWirelessListener, TrustPersistence, DesktopWirelessPlatform
{
    private readonly DesktopWirelessConfig _config;
    private readonly DesktopWirelessSession _session;
    private readonly IWirelessPlatform _platform;
    private readonly string _trustFile;

    public event Action<string>? Log;
    public event Action<int>? ControlListening;
    public event Action<string>? PhoneConnected;
    public event Action<bool>? HandshakeCompleted;
    public event Action<string>? AuthStarted;
    public event Action<string>? PinCode;
    public event Action<string>? Authenticated;
    public event Action<string>? DeviceSessionReady;
    public event Action<int>? ProjectionRequested;
    public event Action<int, int, int, bool, bool>? VideoNegotiated;
    public event Action? PlayAccepted;
    public event Action? VideoStarted;
    public event Action? ProjectionPaused;
    public event Action<string, string>? Diagnostic;
    public event Action<string>? Ended;
    public event Action<byte[], long, bool>? VideoFrame;

    /// <summary>手机声音：PCM 载荷、采样率、声道数、位深、编码、字节序、出声通道。</summary>
    public event Action<byte[], int, int, int, string, string, string>? AudioPacket;

    /// <summary>音频数据会话的状态和诊断。</summary>
    public event Action<string>? AudioEvent;

    /// <summary>手机开始/改变麦克风采集：采样率、声道、编码。</summary>
    public event Action<int, int, string>? MicStarted;

    public event Action? MicStopped;
    public event Action<string>? MicEvent;

    /// <summary>蓝牙控制监听已开好：显示二维码和连接码。</summary>
    public event Action<string, string>? PairingReady;
    public event Action<string>? WirelessStatus;

    public WirelessSessionHost(WirelessOptions options, IWirelessPlatform platform)
    {
        _platform = platform;
        _trustFile = options.TrustFile;
        _config = new DesktopWirelessConfig(
            options.IdentityJson,
            options.BluetoothAddress,
            options.Width,
            options.Height,
            options.Fps,
            options.Dpi,
            options.Density,
            options.Gop,
            options.Bitrate,
            options.Touch,
            options.KeyInput,
            options.MediaKeyInput,
            options.Audio,
            Environment.MachineName,
            options.Mic);
        _session = new DesktopWirelessSession(_config, this, this, this);

        platform.Log += message => Emit(Log, message);
        platform.RfcommListening += (id, channel) => _session.onRfcommListening(id, channel);
        platform.RfcommAccepted += (id, address) => _session.onRfcommAccepted(id, address);
        platform.RfcommData += (id, data) => _session.onRfcommData(id, data);
        platform.RfcommConnected += id => _session.onRfcommConnected(id);
        platform.RfcommClosed += id => _session.onRfcommClosed(id);
        platform.RfcommError += (id, message) => _session.onRfcommError(id, message);
        platform.WifiReady += (id, ip, ssid, bssid, password, frequency) =>
            _session.onWifiReady(id, ip, ssid, bssid, password, frequency);
        platform.WifiError += (id, message) => _session.onWifiError(id, message);
        platform.WifiClosed += id => _session.onWifiClosed(id);
    }

    public byte[]? CarInfo => null;

    public void Start() => _session.start();
    public void Stop() => _session.stop();
    public void Close() => _session.close();
    public int PeerCount => _session.peerCount();
    public bool ClearTrust() => _session.clearTrust();

    public void SetViewport(int viewWidth, int viewHeight, int videoWidth, int videoHeight) =>
        _session.setViewport(viewWidth, viewHeight, videoWidth, videoHeight);

    public void PointerDown(int pointerId, float x, float y) => _session.pointerDown(pointerId, x, y);

    public void PointerMove(int[] ids, float[] xs, float[] ys) => _session.pointerMove(ids, xs, ys);

    public void PointerUp(int pointerId, float x, float y) => _session.pointerUp(pointerId, x, y);

    public void PointerCancel() => _session.pointerCancel();

    public void KeyDown(int keyCode, long metaState) => _session.keyDown(keyCode, metaState);

    public void KeyUp(int keyCode, long metaState) => _session.keyUp(keyCode, metaState);

    // ------------------------------------------------------------ DesktopWirelessPlatform（协议线程）
    // 只转发给应用层的实现；平台动作必须立刻返回。

    public void listenRfcomm(int id, string uuid, int acceptId, bool needChannelNumber, string serviceName)
    {
        Emit(Log, $"平台：开 RFCOMM 监听 id={id}。needChannel={needChannelNumber}，uuid={uuid}");
        _platform.ListenRfcomm(id, uuid, acceptId, needChannelNumber, serviceName);
    }

    public void connectRfcomm(int id, string address, string uuid, int channel)
    {
        Emit(Log, $"平台：主动连 RFCOMM id={id}，通道={channel}");
        _platform.ConnectRfcomm(id, address, uuid, channel);
    }

    public void writeRfcomm(int id, byte[] data)
    {
        Emit(Log, $"平台：写 RFCOMM id={id}，{data.Length} 字节");
        _platform.WriteRfcomm(id, data);
    }

    public void closeRfcomm(int id)
    {
        Emit(Log, $"平台：关 RFCOMM id={id}");
        _platform.CloseRfcomm(id);
    }

    public void startBleDiscovery(string serviceUuid, byte[] serviceData) =>
        _platform.StartBleDiscovery(serviceUuid, serviceData);

    public void stopBleDiscovery() => _platform.StopBleDiscovery();

    public void startWifi(int id)
    {
        Emit(Log, $"平台：准备 WiFi 网络 id={id}");
        _platform.StartWifi(id);
    }

    public void stopWifi(int id)
    {
        Emit(Log, $"平台：关 WiFi 网络 id={id}");
        _platform.StopWifi(id);
    }

    // ------------------------------------------------------------ DesktopListener（公共事件）

    public void onLog(string message) => Emit(Log, message);

    public void onControlListening(int port) => Emit(ControlListening, port);

    public void onPhoneConnected(string phoneIp) => Emit(PhoneConnected, phoneIp);

    public void onHandshakeCompleted(bool encrypted) => Emit(HandshakeCompleted, encrypted);

    public void onAuthStarted(string mode) => Emit(AuthStarted, mode);

    public void onPinCode(string pinCode) => Emit(PinCode, pinCode);

    public void onAuthenticated(string mode) => Emit(Authenticated, mode);

    public void onDeviceSessionReady(string keepAlive) => Emit(DeviceSessionReady, keepAlive);

    public void onProjectionRequested(int port) => Emit(ProjectionRequested, port);

    public void onVideoNegotiated(int width, int height, int fps, bool touchInput, bool keyInput)
    {
        try { VideoNegotiated?.Invoke(width, height, fps, touchInput, keyInput); } catch { }
    }

    public void onPlayAccepted() => Emit(PlayAccepted);

    public void onVideoStarted() => Emit(VideoStarted);

    public void onProjectionPaused() => Emit(ProjectionPaused);

    public void onDiagnostic(string layer, string message) => Emit2(Diagnostic, layer, message);

    /// <summary>WiFi 阶段的有线会话结束；最终结束由 onWirelessEnded 给，不在这里触发 UI 收尾。</summary>
    public void onEnded(string reason) => Emit(WirelessStatus, "WiFi 阶段结束：" + reason);

    public void onVideoFrame(byte[] data, long ptsMicros, bool keyFrame)
    {
        try { VideoFrame?.Invoke(data, ptsMicros, keyFrame); } catch { }
    }

    // ------------------------------------------------------------ DesktopWirelessListener（无线事件）

    public void onWirelessPairingReady(string qrCode, string pinCode)
    {
        Emit(Log, "无线：蓝牙控制监听已开好，二维码/连接码已生成");
        Emit2(PairingReady, qrCode, pinCode);
        Emit(PinCode, pinCode);
    }

    public void onWirelessPhoneBluetoothConnected(string address) =>
        Emit(WirelessStatus, "手机蓝牙已连上");

    public void onWirelessHandshakeCompleted(bool encrypted)
    {
        Emit(Log, $"无线：蓝牙握手完成（加密={encrypted}）");
        Emit(WirelessStatus, "蓝牙握手完成");
    }

    public void onWirelessDataChannelNegotiated(int frequencyMhz)
    {
        Emit(Log, $"无线：手机确认 WiFi 频率 {frequencyMhz} MHz");
        Emit(WirelessStatus, $"手机确认 WiFi 频率 {frequencyMhz} MHz");
    }

    public void onWirelessWifiNetworkReady(int frequencyMhz)
    {
        Emit(Log, $"无线：WiFi 网络已就绪（{frequencyMhz} MHz）");
        Emit(WirelessStatus, $"WiFi 网络已就绪（{frequencyMhz} MHz）");
    }

    public void onWirelessConnectionInfoSent(int port, string phoneMac, int channel)
    {
        Emit(Log, $"无线：已把 WiFi 信息发给手机（端口 {port}，信道 {channel}）");
        Emit(WirelessStatus, $"已把 WiFi 信息发给手机，等待手机连入（端口 {port}）");
    }

    public void onWirelessAwaitingPhone(int status) => Emit(WirelessStatus, "等待手机上确认");

    public void onAudioPacket(
        byte[] data, int sampleRate, int channels, int bitsPerSample,
        string codec, string byteOrder, string route)
    {
        try { AudioPacket?.Invoke(data, sampleRate, channels, bitsPerSample, codec, byteOrder, route); } catch { }
    }

    public void onAudioEvent(string message) => Emit(AudioEvent, message);

    public void onMicStarted(int sampleRate, int channels, string codec)
    {
        try { MicStarted?.Invoke(sampleRate, channels, codec); } catch { }
    }

    public void onMicStopped()
    {
        try { MicStopped?.Invoke(); } catch { }
    }

    public void onMicEvent(string message) => Emit(MicEvent, message);

    /// <summary>把电脑麦克风采到的一块 PCM 交给会话（16 位、按手机协商的采样率/声道）。</summary>
    public void SendMicAudio(byte[] data) => _session.sendMicAudio(data);

    public void onWirelessEnded(string reason)
    {
        Emit(Log, "无线会话结束：" + reason);
        Emit(Ended, reason);
    }

    // ------------------------------------------------------------ TrustPersistence（DPAPI）

    public byte[] load() => TrustFileStore.Read(_trustFile)!;

    public bool save(byte[] data) => TrustFileStore.Write(_trustFile, data);

    public bool clear() => TrustFileStore.Delete(_trustFile);

    // ------------------------------------------------------------ helpers

    private static void Emit<T>(Action<T>? handler, T value)
    {
        try { handler?.Invoke(value); } catch { }
    }

    private static void Emit(Action? handler)
    {
        try { handler?.Invoke(); } catch { }
    }

    private static void Emit2(Action<string, string>? handler, string a, string b)
    {
        try { handler?.Invoke(a, b); } catch { }
    }
}
