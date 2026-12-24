using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace OpenHC.Desktop.Wireless;

/// <summary>配对期间发布上游提供的 HiCar BLE 服务数据。</summary>
internal sealed class BleDiscovery(Action<string> log)
{
    private readonly object _gate = new();
    private GattServiceProvider? _provider;
    private bool _stopped;

    public async Task StartAsync(Guid serviceUuid, byte[] serviceData)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;

        try
        {
            var result = await GattServiceProvider.CreateAsync(serviceUuid);
            lock (_gate)
            {
                if (_stopped) return;
                if (result.Error != BluetoothError.Success || result.ServiceProvider is not { } provider)
                {
                    log($"BLE 发现服务不可用：{result.Error}，可以继续扫码");
                    return;
                }

                using var writer = new DataWriter();
                writer.WriteBytes(serviceData);
                var parameters = new GattServiceProviderAdvertisingParameters
                {
                    IsConnectable = true,
                    IsDiscoverable = true,
                    ServiceData = writer.DetachBuffer(),
                };
                provider.AdvertisementStatusChanged += OnAdvertisementStatusChanged;
                _provider = provider;
                provider.StartAdvertising(parameters);
            }
        }
        catch (Exception e)
        {
            Stop();
            log($"BLE 发现广播启动失败：{e.Message}，可以继续扫码");
        }
    }

    public void Stop()
    {
        GattServiceProvider? provider;
        lock (_gate)
        {
            _stopped = true;
            provider = _provider;
            _provider = null;
        }

        if (provider == null) return;
        provider.AdvertisementStatusChanged -= OnAdvertisementStatusChanged;
        try { provider.StopAdvertising(); }
        catch (Exception e) { log("BLE 发现广播停止失败：" + e.Message); }
    }

    private void OnAdvertisementStatusChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args) =>
        log($"BLE 发现广播：{args.Status}（{args.Error}）");
}
