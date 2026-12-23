using System.Globalization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace OpenHC.Desktop.Wireless;

/// <summary>
/// 电脑主动发起的系统蓝牙配对：走 WinRT 的 SSP，手机侧弹系统配对确认，
/// 电脑侧按 ceremony（配对码的显示/输入/核对）回调界面。
/// 这是 Windows 系统配对，和 OpenHC 自己的 6 位连接码无关。
/// </summary>
internal static class BluetoothPairing
{
    internal enum PromptKind
    {
        /// <summary>手机显示配对码，用户在电脑上输入。</summary>
        ProvidePin,
        /// <summary>电脑显示配对码，用户在手机上输入。</summary>
        DisplayPin,
        /// <summary>两边显示同一个码，用户核对是否一致。</summary>
        ConfirmPinMatch,
    }

    internal sealed record Prompt(PromptKind Kind, string DeviceName, string? Pin);

    internal readonly record struct Answer(bool Accept, string? Pin);

    internal sealed record Result(bool Success, bool AlreadyPaired, string Message);

    /// <summary>`AA:BB:CC:DD:EE:FF` → 48 位蓝牙地址；解析失败返回 false。</summary>
    public static bool TryParseAddress(string? text, out ulong address)
    {
        address = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = new string(text.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return false;
        return ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);
    }

    public static string FormatAddress(ulong address)
    {
        var hex = (address & 0xFFFFFFFFFFFFUL).ToString("X12", CultureInfo.InvariantCulture);
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public static async Task<bool> IsPairedAsync(ulong address)
    {
        var device = await BluetoothDevice.FromBluetoothAddressAsync(address);
        return device?.DeviceInformation?.Pairing?.IsPaired == true;
    }

    public static async Task<Result> PairAsync(
        ulong address,
        string deviceName,
        Func<Prompt, CancellationToken, Task<Answer>> prompt,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        BluetoothDevice? device;
        try
        {
            device = await BluetoothDevice.FromBluetoothAddressAsync(address);
        }
        catch (Exception e)
        {
            return new Result(false, false, "按蓝牙地址取设备失败：" + e.Message);
        }

        if (device == null)
            return new Result(false, false, "系统里找不到这台蓝牙设备（可能已经离开范围）。");

        var info = device.DeviceInformation;
        if (info.Pairing.IsPaired)
            return new Result(true, true, "手机和电脑已经配对");

        var name = string.IsNullOrWhiteSpace(device.Name) ? deviceName : device.Name;
        var custom = info.Pairing.Custom;

        async void OnPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                switch (args.PairingKind)
                {
                    case DevicePairingKinds.ProvidePin:
                    {
                        var answer = await prompt(new Prompt(PromptKind.ProvidePin, name, null), cancellationToken);
                        if (answer.Accept && !string.IsNullOrWhiteSpace(answer.Pin)) args.Accept(answer.Pin);
                        break;
                    }
                    case DevicePairingKinds.DisplayPin:
                    {
                        var answer = await prompt(new Prompt(PromptKind.DisplayPin, name, args.Pin), cancellationToken);
                        if (answer.Accept) args.Accept();
                        break;
                    }
                    case DevicePairingKinds.ConfirmPinMatch:
                    {
                        var answer = await prompt(new Prompt(PromptKind.ConfirmPinMatch, name, args.Pin), cancellationToken);
                        if (answer.Accept) args.Accept();
                        break;
                    }
                    default:
                        // ConfirmOnly：电脑不用输码，手机侧点「配对」就行。
                        args.Accept();
                        break;
                }
            }
            catch (Exception e)
            {
                log("蓝牙配对：处理配对请求失败：" + e.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        custom.PairingRequested += OnPairingRequested;
        try
        {
            log($"蓝牙配对：向 {name}（{FormatAddress(address)}）发起系统配对，等待手机确认");
            var operation = custom.PairAsync(
                DevicePairingKinds.ConfirmOnly | DevicePairingKinds.DisplayPin |
                DevicePairingKinds.ProvidePin | DevicePairingKinds.ConfirmPinMatch,
                DevicePairingProtectionLevel.Encryption);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var result = await operation.AsTask(timeout.Token);
                log("蓝牙配对：系统返回 " + result.Status);
                if (result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)
                {
                    return new Result(true, result.Status == DevicePairingResultStatus.AlreadyPaired, "配对成功");
                }

                var message = result.Status switch
                {
                    DevicePairingResultStatus.AuthenticationFailure => "认证失败：手机拒绝了配对，或配对码不正确",
                    DevicePairingResultStatus.AuthenticationTimeout => "配对超时：手机没有及时确认",
                    DevicePairingResultStatus.ConnectionRejected => "手机拒绝了蓝牙连接",
                    DevicePairingResultStatus.AccessDenied => "Windows 拒绝了配对请求",
                    _ => "配对失败（" + result.Status + "）",
                };
                return new Result(false, false, message);
            }
            catch (OperationCanceledException)
            {
                try { operation.Cancel(); } catch { }
                return new Result(false, false, cancellationToken.IsCancellationRequested ? "配对已取消" : "配对超时：手机没有确认");
            }
        }
        catch (Exception e)
        {
            return new Result(false, false, "发起配对失败：" + e.Message);
        }
        finally
        {
            custom.PairingRequested -= OnPairingRequested;
        }
    }
}
