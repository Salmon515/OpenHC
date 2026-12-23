using System.Runtime.InteropServices;

namespace OpenHC.Desktop.Usb;

/// <summary>
/// 把 91 字节 carInfo 用一次厂商控制传输发给手机（请求类型 0x40、请求 0x34、值 0、索引 0xA0），
/// 手机收到后约 1～2 秒重新枚举成 CDC-NCM 网卡。
///
/// Windows 上 libusb 只能访问绑定了 WinUSB 驱动的接口；所以第一次使用前要把手机的 USB 接口
/// 用 Zadig 装成 WinUSB（见 README）。装好后这里不需要 claim 任何接口，直接对设备发控制传输。
/// </summary>
internal static class CarInfoSender
{
    public sealed record Result(bool Ok, string Message);

    private const ushort VendorHuawei = 0x12D1;
    private const ushort VendorHonor = 0x339B;

    // 普通状态（MTP/大容量存储等）才响应 carInfo；0x5000 是开着 USB 调试时的产品号。
    private static readonly HashSet<ushort> NormalProducts = new() { 0x107D, 0x107E, 0x107F };
    private const ushort ProductUsbDebugging = 0x5000;

    private const byte RequestType = 0x40;
    private const byte RequestCarInfo = 0x34;
    private const ushort CarInfoIndex = 0xA0;

    public static Result Send(byte[] carInfo, Action<string>? log = null)
    {
        if (carInfo.Length != 91) return new Result(false, $"carInfo 长度 {carInfo.Length}，应为 91");

        IntPtr context = IntPtr.Zero;
        try
        {
            var rc = LibUsb.libusb_init(out context);
            if (rc != 0) return new Result(false, $"libusb 初始化失败：{LibUsb.ErrorText(rc)}");

            var count = (long)LibUsb.libusb_get_device_list(context, out var list);
            if (count < 0) return new Result(false, $"枚举 USB 设备失败：{LibUsb.ErrorText((int)count)}");

            try
            {
                var sawPhone = false;
                var sawDebugging = false;
                var seenProducts = new List<string>();
                var lastOpenError = (code: 0, product: (ushort)0);

                for (long i = 0; i < count; i++)
                {
                    var device = Marshal.ReadIntPtr(list, (int)i * IntPtr.Size);
                    if (device == IntPtr.Zero) break;
                    if (LibUsb.libusb_get_device_descriptor(device, out var descriptor) != 0) continue;

                    if (descriptor.idVendor != VendorHuawei && descriptor.idVendor != VendorHonor) continue;
                    sawPhone = true;
                    seenProducts.Add($"0x{descriptor.idProduct:X4}");

                    if (descriptor.idProduct == ProductUsbDebugging)
                    {
                        sawDebugging = true;
                        continue;
                    }
                    if (!NormalProducts.Contains(descriptor.idProduct)) continue;

                    var opened = TrySend(device, descriptor.idProduct, carInfo, log);
                    if (opened.Ok) return new Result(true, opened.Message);
                    lastOpenError = (opened.Code, descriptor.idProduct);
                }

                if (sawDebugging)
                    return new Result(false, "手机的 USB 调试开着。HiCar 有线连接要求关闭手机的「USB 调试」，关掉后拔插一次数据线。");

                if (lastOpenError.code != 0)
                    return new Result(false,
                        $"找到手机（产品号 0x{lastOpenError.product:X4}）但打不开：{LibUsb.ErrorText(lastOpenError.code)}。" +
                        LibUsb.Hint(lastOpenError.code) + "。");

                if (!sawPhone)
                    return new Result(false,
                        "没有找到可访问的华为/荣耀手机。请确认：\n" +
                        "1. 数据线已连接，手机上选择「传输文件」，不要开 USB 调试；\n" +
                        "2. 已经用 Zadig 给手机的 USB 接口安装 WinUSB 驱动（一次性，见 README）；\n" +
                        "3. 装完驱动后拔插一次手机。");

                return new Result(false,
                    $"找到华为/荣耀设备（产品号 {string.Join(", ", seenProducts.Distinct())}），但不是可发 carInfo 的普通状态。\n" +
                    "请把手机切到「传输文件」模式、关闭 USB 调试，然后拔插一次数据线。");
            }
            finally
            {
                LibUsb.libusb_free_device_list(list, 1);
            }
        }
        catch (DllNotFoundException)
        {
            return new Result(false, "找不到 libusb-1.0.dll（应随程序放在 exe 旁边）。");
        }
        catch (BadImageFormatException)
        {
            return new Result(false, "libusb-1.0.dll 位数不对（需要 x64 版本）。");
        }
        catch (Exception e)
        {
            return new Result(false, $"发送 carInfo 出错：{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            if (context != IntPtr.Zero) LibUsb.libusb_exit(context);
        }
    }

    private sealed record AttemptResult(bool Ok, string Message, int Code = 0);

    private static AttemptResult TrySend(IntPtr device, ushort productId, byte[] carInfo, Action<string>? log)
    {
        var rc = LibUsb.libusb_open(device, out var handle);
        if (rc != 0)
            return new AttemptResult(false, $"打开设备失败：{LibUsb.ErrorText(rc)}", rc);

        try
        {
            var last = -1;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                last = LibUsb.libusb_control_transfer(
                    handle, RequestType, RequestCarInfo, 0, CarInfoIndex, carInfo, (ushort)carInfo.Length, 1000);
                if (last == carInfo.Length)
                {
                    log?.Invoke($"carInfo 已发送（{last} 字节，产品号 0x{productId:X4}）");
                    return new AttemptResult(true, $"carInfo 已发送（{last} 字节）");
                }
                log?.Invoke($"carInfo 第 {attempt} 次发送返回 {last}（{LibUsb.ErrorText(Math.Min(last, 0))}）");
                if (attempt < 3) Thread.Sleep(300);
            }

            return new AttemptResult(false,
                $"carInfo 发送失败：{LibUsb.ErrorText(Math.Min(last, 0))}，{LibUsb.Hint(Math.Min(last, 0))}", last);
        }
        finally
        {
            LibUsb.libusb_close(handle);
        }
    }
}
