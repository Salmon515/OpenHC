using System.Management;
using System.Security.Principal;
using System.Text;
using OpenHC.Desktop.Usb;
using OpenHC.Desktop.Wireless;

namespace OpenHC.Desktop;

/// <summary>给用户排查 USB/驱动问题的一页诊断信息。不包含身份资产和配对密钥。</summary>
internal static class UsbDiagnostics
{
    public static string Run()
    {
        var text = new StringBuilder();
        text.AppendLine("OpenHC 电脑版 USB 诊断");
        text.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"系统：{Environment.OSVersion.VersionString}（Build {Environment.OSVersion.Version.Build}，" +
                        $"{(Environment.Is64BitProcess ? "x64" : "非 x64")}）");
        text.AppendLine($"管理员：{IsAdministrator()}");
        text.AppendLine($"程序目录：{AppContext.BaseDirectory}");

        var dll = Path.Combine(AppContext.BaseDirectory, "libusb-1.0.dll");
        text.AppendLine($"libusb-1.0.dll：{(File.Exists(dll) ? "存在" : "缺失")}");
        var inf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "usbncm.inf");
        text.AppendLine($"Windows UsbNcm 驱动包：{(File.Exists(inf) ? "存在（" + inf + "）" : "缺失")}");
        text.AppendLine();

        text.AppendLine("== libusb 能看到的华为/荣耀设备 ==");
        try
        {
            text.AppendLine(DescribeUsbDevices());
        }
        catch (Exception e)
        {
            text.AppendLine($"枚举失败：{e.GetType().Name}: {e.Message}");
        }
        text.AppendLine();

        text.AppendLine("== 网络适配器（华为 VID / UsbNcm） ==");
        try
        {
            text.AppendLine(DescribeAdapters());
        }
        catch (Exception e)
        {
            text.AppendLine($"查询失败：{e.GetType().Name}: {e.Message}");
        }

        text.AppendLine();
        text.AppendLine("== 当前 WiFi（无线连接用） ==");
        try
        {
            text.AppendLine(WifiNetworkManager.DescribeCurrent());
        }
        catch (Exception e)
        {
            text.AppendLine($"查询失败：{e.GetType().Name}: {e.Message}");
        }

        text.AppendLine();
        text.AppendLine("排查提示：");
        text.AppendLine("1. 手机要用数据线连接，选择「传输文件」，关闭 USB 调试。");
        text.AppendLine("2. 第一次使用前用 Zadig 给手机的 USB 接口装 WinUSB（只选接口，不选整个复合设备）。");
        text.AppendLine("3. 装完 WinUSB 后拔插手机；发 carInfo 后 Windows 应出现一块 UsbNcm 网卡。");
        text.AppendLine("4. 如果这里看不到手机，但设备管理器里有，说明 WinUSB 还没装对。");
        text.AppendLine("5. 无线连接：电脑和手机连同一个 WiFi（或同一局域网），在设置里填 WiFi 密码，点「无线连接」后扫码；USB 调试可以继续开着。");
        return text.ToString();
    }

    private static string DescribeUsbDevices()
    {
        var text = new StringBuilder();
        IntPtr context = IntPtr.Zero;
        try
        {
            if (LibUsb.libusb_init(out context) != 0) return "libusb 初始化失败";
            var count = (long)LibUsb.libusb_get_device_list(context, out var list);
            if (count < 0) return "libusb 枚举失败：" + LibUsb.ErrorText((int)count);
            try
            {
                var found = 0;
                for (long i = 0; i < count; i++)
                {
                    var device = System.Runtime.InteropServices.Marshal.ReadIntPtr(list, (int)i * IntPtr.Size);
                    if (device == IntPtr.Zero) break;
                    if (LibUsb.libusb_get_device_descriptor(device, out var descriptor) != 0) continue;
                    if (descriptor.idVendor != 0x12D1 && descriptor.idVendor != 0x339B) continue;
                    found++;
                    var open = LibUsb.libusb_open(device, out var handle);
                    var access = open == 0 ? "可打开" : $"打不开：{LibUsb.ErrorText(open)}";
                    if (open == 0)
                    {
                        try { LibUsb.libusb_close(handle); } catch { }
                    }
                    text.AppendLine($"- VID 0x{descriptor.idVendor:X4} PID 0x{descriptor.idProduct:X4}：{access}");
                }
                if (found == 0)
                    text.AppendLine("（没有。可能没装 WinUSB、手机没插、或在充电/仅调试模式）");
            }
            finally
            {
                LibUsb.libusb_free_device_list(list, 1);
            }
            return text.ToString();
        }
        finally
        {
            if (context != IntPtr.Zero) LibUsb.libusb_exit(context);
        }
    }

    private static string DescribeAdapters()
    {
        var text = new StringBuilder();
        using var searcher = new ManagementObjectSearcher(
            "SELECT NetConnectionID, NetConnectionStatus, NetEnabled, PNPDeviceID, Name, Description, ServiceName, InterfaceIndex " +
            "FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL");
        using var results = searcher.Get();
        var found = 0;
        foreach (ManagementObject item in results)
        {
            using (item)
            {
                var pnp = (item["PNPDeviceID"] as string) ?? "";
                var service = (item["ServiceName"] as string) ?? "";
                var description = (item["Description"] as string) ?? "";
                var isHuawei = pnp.Contains("VID_12D1", StringComparison.OrdinalIgnoreCase) ||
                               pnp.Contains("VID_339B", StringComparison.OrdinalIgnoreCase);
                var isNcm = service.Equals("UsbNcm", StringComparison.OrdinalIgnoreCase) ||
                            description.Contains("NCM", StringComparison.OrdinalIgnoreCase);
                if (!isHuawei && !isNcm) continue;
                found++;
                var name = item["NetConnectionID"] as string ?? "";
                var status = Convert.ToInt32(item["NetConnectionStatus"] ?? 0);
                var enabled = Convert.ToBoolean(item["NetEnabled"] ?? false);
                text.AppendLine($"- {name}（{description}）状态={status} 启用={enabled} Service={service}");
                text.AppendLine($"  PNP：{pnp}");
                try
                {
                    foreach (var address in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (!string.Equals(address.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        var ip = address.GetIPProperties().UnicastAddresses
                            .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                        text.AppendLine($"  IPv4：{(ip == null ? "（无）" : ip.Address.ToString())}");
                    }
                }
                catch
                {
                }
            }
        }
        if (found == 0)
            text.AppendLine("（没有。发 carInfo 之前本来就不会有；如果手机已切成 NCM 却没有这块网卡，说明 UsbNcm 没绑定上。）");
        return text.ToString();
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
