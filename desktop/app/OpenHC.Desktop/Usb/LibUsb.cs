using System.Runtime.InteropServices;

namespace OpenHC.Desktop.Usb;

/// <summary>libusb-1.0 的最小 P/Invoke 封装，只用来发 carInfo。</summary>
internal static class LibUsb
{
    private const string Dll = "libusb-1.0";

    public const int ErrorAccess = -3;
    public const int ErrorNoDevice = -4;
    public const int ErrorNotFound = -5;
    public const int ErrorTimeout = -7;
    public const int ErrorNotSupported = -12;

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public ushort bcdUSB;
        public byte bDeviceClass;
        public byte bDeviceSubClass;
        public byte bDeviceProtocol;
        public byte bMaxPacketSize0;
        public ushort idVendor;
        public ushort idProduct;
        public ushort bcdDevice;
        public byte iManufacturer;
        public byte iProduct;
        public byte iSerialNumber;
        public byte bNumConfigurations;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_init(out IntPtr context);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_exit(IntPtr context);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint libusb_get_device_list(IntPtr context, out IntPtr list);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_free_device_list(IntPtr list, int unrefDevices);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_device_descriptor(IntPtr device, out DeviceDescriptor descriptor);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_open(IntPtr device, out IntPtr handle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_close(IntPtr handle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_control_transfer(
        IntPtr handle,
        byte requestType,
        byte request,
        ushort value,
        ushort index,
        byte[] data,
        ushort length,
        uint timeout);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr libusb_strerror(int code);

    public static string ErrorText(int code)
    {
        try
        {
            var pointer = libusb_strerror(code);
            return pointer == IntPtr.Zero ? $"错误 {code}" : Marshal.PtrToStringUTF8(pointer) ?? $"错误 {code}";
        }
        catch
        {
            return $"错误 {code}";
        }
    }

    public static string Hint(int code) => code switch
    {
        ErrorAccess => "没有访问权限：请以管理员身份运行，或检查 WinUSB 驱动是否装对",
        ErrorNotFound or ErrorNoDevice => "设备不在或已被拔出",
        ErrorNotSupported => "这个接口没有装 WinUSB 驱动（见 README 的 Zadig 说明）",
        ErrorTimeout => "设备没有响应（手机还没准备好，可重试）",
        _ => "USB 访问失败",
    };
}
