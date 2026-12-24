using OpenHC.Core;

namespace OpenHC.Desktop.Wireless;

/// <summary>
/// 无线平台层的组合：蓝牙 RFCOMM + 同一局域网 WiFi。
/// 事件在各自的线程上触发，WirelessSessionHost 会转交到协议线程。
/// </summary>
internal sealed class WirelessPlatform : IWirelessPlatform, IDisposable
{
    public event Action<string>? Log;
    public event Action<int, int>? RfcommListening;
    public event Action<int, string>? RfcommAccepted;
    public event Action<int, byte[]>? RfcommData;
    public event Action<int>? RfcommConnected;
    public event Action<int>? RfcommClosed;
    public event Action<int, string>? RfcommError;
    public event Action<int, string, string, string, string, int>? WifiReady;
    public event Action<int, string>? WifiError;
    public event Action<int>? WifiClosed;

    private readonly BluetoothRfcommServer _bluetooth;
    private readonly BleDiscovery _discovery;
    private readonly WifiNetworkManager _wifi;

    public WirelessPlatform(WirelessNetworkSettings settings)
    {
        _bluetooth = new BluetoothRfcommServer(
            (id, channel) => RfcommListening?.Invoke(id, channel),
            (id, address) => RfcommAccepted?.Invoke(id, address),
            (id, data) => RfcommData?.Invoke(id, data),
            id => RfcommClosed?.Invoke(id),
            (id, message) => RfcommError?.Invoke(id, message),
            message => Log?.Invoke(message));
        _discovery = new BleDiscovery(message => Log?.Invoke(message));
        _wifi = new WifiNetworkManager(
            settings,
            (id, ip, ssid, bssid, password, frequency) =>
                WifiReady?.Invoke(id, ip, ssid, bssid, password, frequency),
            (id, message) => WifiError?.Invoke(id, message),
            message => Log?.Invoke(message));
    }

    public static string? LocalBluetoothAddress() => BluetoothRfcommServer.LocalAddress();

    public void ListenRfcomm(int id, string uuid, int acceptId, bool needChannelNumber, string serviceName) =>
        _bluetooth.Listen(id, uuid, acceptId, needChannelNumber, serviceName);

    public void ConnectRfcomm(int id, string address, string uuid, int channel) =>
        RfcommError?.Invoke(id, "暂不支持车机主动回连；请用手机扫码连接。");

    public void WriteRfcomm(int id, byte[] data) => _bluetooth.Write(id, data);

    public void CloseRfcomm(int id) => _bluetooth.Close(id);

    public void StartBleDiscovery(string serviceUuid, byte[] serviceData) =>
        _ = _discovery.StartAsync(Guid.Parse(serviceUuid), serviceData);

    public void StopBleDiscovery() => _discovery.Stop();

    public void StartWifi(int id) => _wifi.Start(id);

    public void StopWifi(int id) => _wifi.Stop(id);

    public void Dispose()
    {
        _discovery.Stop();
        _bluetooth.Dispose();
    }
}
