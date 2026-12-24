using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using InTheHand.Net;
using InTheHand.Net.Bluetooth;
using InTheHand.Net.Sockets;
using Windows.Networking.Sockets;

namespace OpenHC.Desktop.Wireless;

/// <summary>
/// Windows 蓝牙 RFCOMM 服务端：
/// - 控制服务（needChannelNumber=false）用 32feet/WinRT，带 SDP 记录，手机扫码后按 UUID 找过来；
/// - 认证子通道（needChannelNumber=true）优先用带 SDP 的监听，无法取得通道号时改用原生 Winsock。
/// 每个监听只接受一条连接，由会话负责关闭监听和已接入的连接；数据读写各自线程。
/// </summary>
internal sealed class BluetoothRfcommServer : IDisposable
{
    private readonly Action<int, int> _onListening;
    private readonly Action<int, string> _onAccepted;
    private readonly Action<int, byte[]> _onData;
    private readonly Action<int> _onClosed;
    private readonly Action<int, string> _onError;
    private readonly Action<string> _log;

    private readonly object _gate = new();
    private readonly Dictionary<int, ManagedListener> _managed = new();
    private readonly Dictionary<int, RawListener> _raw = new();
    private readonly Dictionary<int, RfcommConnection> _connections = new();

    public BluetoothRfcommServer(
        Action<int, int> onListening,
        Action<int, string> onAccepted,
        Action<int, byte[]> onData,
        Action<int> onClosed,
        Action<int, string> onError,
        Action<string> log)
    {
        _onListening = onListening;
        _onAccepted = onAccepted;
        _onData = onData;
        _onClosed = onClosed;
        _onError = onError;
        _log = log;
    }

    /// <summary>电脑蓝牙适配器的真实公共地址，`AA:BB:CC:DD:EE:FF`；没有蓝牙或蓝牙关闭时返回 null。</summary>
    public static string? LocalAddress()
    {
        try
        {
            var radio = BluetoothRadio.Default;
            return radio == null ? null : FormatBluetooth(radio.LocalAddress.ToString());
        }
        catch
        {
            return null;
        }
    }

    public void Listen(int id, string uuid, int acceptId, bool needChannelNumber, string serviceName)
    {
        try
        {
            StartManaged(id, Guid.Parse(uuid), acceptId, serviceName, needChannelNumber);
        }
        catch (Exception e)
        {
            _onError(id, "开蓝牙监听失败：" + e.Message);
        }
    }

    private void StartManaged(int id, Guid uuid, int acceptId, string serviceName, bool needChannelNumber)
    {
        var listener = new BluetoothListener(uuid) { ServiceName = serviceName };
        listener.Start();
        var channel = needChannelNumber ? ReadChannel(listener) : 0;
        if (needChannelNumber && channel == 0)
        {
            try { listener.Stop(); } catch { }
            _log("蓝牙：SDP 监听拿不到 RFCOMM 通道号，改用原生通道");
            StartRaw(id, acceptId);
            return;
        }
        _log($"蓝牙监听已开：uuid={uuid}，通道={(needChannelNumber ? channel.ToString() : "由手机按 SDP 查")}");
        var entry = new ManagedListener(listener);
        lock (_gate) _managed[id] = entry;
        _onListening(id, channel);
        var thread = new Thread(() => AcceptManaged(id, entry, acceptId))
        {
            IsBackground = true,
            Name = "OpenHC-BtAccept",
        };
        entry.Thread = thread;
        thread.Start();
    }

    /// <summary>
    /// 32feet 的 Windows 实现内部用 WinRT `StreamSocketListener`；它绑定的 `LocalPort` 就是系统分配的
    /// RFCOMM 通道号。版本锁定在 4.2.2，私有字段名变化时退回原生通道。
    /// </summary>
    private static int ReadChannel(BluetoothListener listener)
    {
        try
        {
            var inner = typeof(BluetoothListener)
                .GetField("_bluetoothListener", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(listener);
            var socketListener = inner?.GetType()
                .GetField("listener", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(inner) as StreamSocketListener;
            // WinRT 的 LocalPort 是字符串（服务名/端口），这里就是 RFCOMM 通道号。
            var portText = socketListener?.Information.LocalPort;
            return int.TryParse(portText, out var port) && port is >= 1 and <= 30 ? port : 0;
        }
        catch
        {
            return 0;
        }
    }

    private void AcceptManaged(int listenerId, ManagedListener entry, int acceptId)
    {
        BluetoothClient? client = null;
        try
        {
            client = entry.Listener.AcceptBluetoothClient();
            var address = PeerAddress(client);
            var connection = new RfcommConnection(acceptId, new StreamIo(client.GetStream(), client), _onData, _onClosed, _onError, _log);
            lock (_gate)
            {
                if (!_managed.ContainsKey(listenerId)) return;
                _connections.Add(acceptId, connection);
                client = null; // 已将套接字所有权交给连接。
            }

            // 会话会在认证子通道接入后关闭监听。在此之前保留 SDP 记录和已占用的通道号。
            _log($"蓝牙连接已接受：监听 id={listenerId}，对端 {address}");
            _onAccepted(acceptId, address);
            connection.Start();
        }
        catch (Exception e)
        {
            if (!entry.Closed) _onError(acceptId, "蓝牙接受连接失败：" + e.Message);
        }
        finally
        {
            client?.Dispose();
        }
    }

    private void StartRaw(int id, int acceptId)
    {
        var listener = new RawListener(6, 30);
        lock (_gate) _raw[id] = listener;
        _log($"蓝牙认证监听已开：通道 {listener.Channel}");
        _onListening(id, listener.Channel);
        var thread = new Thread(() => AcceptRaw(id, listener, acceptId))
        {
            IsBackground = true,
            Name = "OpenHC-BtRawAccept",
        };
        listener.Thread = thread;
        thread.Start();
    }

    private void AcceptRaw(int listenerId, RawListener listener, int acceptId)
    {
        var socket = IntPtr.Zero;
        try
        {
            socket = listener.Accept();
            if (socket == IntPtr.Zero) return;
            RawBluetooth.AllowNullAuthentication(socket);
            var address = RawListener.PeerAddress(socket);
            var connection = new RfcommConnection(acceptId, new RawIo(socket), _onData, _onClosed, _onError, _log);
            lock (_gate)
            {
                if (!_raw.ContainsKey(listenerId)) return;
                _connections.Add(acceptId, connection);
                socket = IntPtr.Zero;
            }

            _log($"蓝牙认证连接已接受：{address}");
            _onAccepted(acceptId, address);
            connection.Start();
        }
        catch (Exception e)
        {
            if (!listener.Closed) _onError(acceptId, "蓝牙认证通道接受失败：" + e.Message);
        }
        finally
        {
            if (socket != IntPtr.Zero) RawBluetooth.closesocket(socket);
        }
    }

    public void Write(int id, byte[] data)
    {
        RfcommConnection? connection;
        lock (_gate) _connections.TryGetValue(id, out connection);
        connection?.Write(data);
    }

    public void Close(int id)
    {
        ManagedListener? managed = null;
        RawListener? raw = null;
        RfcommConnection? connection = null;
        lock (_gate)
        {
            _managed.Remove(id, out managed);
            _raw.Remove(id, out raw);
            _connections.Remove(id, out connection);
        }
        managed?.Close();
        raw?.Close();
        connection?.Close();
    }

    public void Dispose()
    {
        List<ManagedListener> managed;
        List<RawListener> raw;
        List<RfcommConnection> connections;
        lock (_gate)
        {
            managed = _managed.Values.ToList();
            raw = _raw.Values.ToList();
            connections = _connections.Values.ToList();
            _managed.Clear();
            _raw.Clear();
            _connections.Clear();
        }
        foreach (var listener in managed) listener.Close();
        foreach (var listener in raw) listener.Close();
        foreach (var connection in connections) connection.Close();
    }

    // ------------------------------------------------------------ helpers

    /// <summary>
    /// 取对端蓝牙地址。32feet 的 Win32 实现能直接给 <c>Socket</c>；net8-windows 的实现内部是
    /// WinRT <c>StreamSocket</c>，<c>Client</c> 会抛 PlatformNotSupportedException，所以反射进去读
    /// <c>Information.RemoteAddress</c>。取不到就返回全 0，不影响连接。
    /// </summary>
    private string PeerAddress(BluetoothClient client)
    {
        try
        {
            if (client.Client.RemoteEndPoint is BluetoothEndPoint endpoint)
                return FormatBluetooth(endpoint.Address.ToString());
        }
        catch
        {
        }

        try
        {
            var remote = FindStreamSocket(client)?.Information.RemoteAddress;
            foreach (var candidate in new[] { remote?.RawName, remote?.CanonicalName, remote?.DisplayName })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                var formatted = FormatBluetooth(candidate);
                if (formatted != candidate) return formatted;
            }
        }
        catch (Exception e)
        {
            _log("蓝牙：读取对端地址失败：" + e.Message);
        }

        _log("蓝牙：没能从连接里取到手机蓝牙地址");
        return "00:00:00:00:00:00";
    }

    /// <summary>32feet 的 Windows 客户端把 WinRT StreamSocket 藏在私有字段里，这里按类型找出来。</summary>
    private static StreamSocket? FindStreamSocket(BluetoothClient client)
    {
        foreach (var field in typeof(BluetoothClient).GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
        {
            object? inner;
            try { inner = field.GetValue(client); } catch { continue; }
            if (inner == null) continue;
            foreach (var innerField in inner.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object? value;
                try { value = innerField.GetValue(inner); } catch { continue; }
                if (value is StreamSocket socket) return socket;
            }
        }
        return null;
    }

    public static string FormatBluetooth(string value)
    {
        var hex = new string(value.Where(c => Uri.IsHexDigit(c)).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return value;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    private static string FormatBluetooth(ulong value)
    {
        var hex = (value & 0xFFFFFFFFFFFFUL).ToString("X12");
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    // ------------------------------------------------------------ 监听/连接对象

    private sealed class ManagedListener
    {
        public ManagedListener(BluetoothListener listener) => Listener = listener;
        public BluetoothListener Listener { get; }
        public Thread? Thread { get; set; }
        public volatile bool Closed;

        public void Close()
        {
            Closed = true;
            try { Listener.Stop(); } catch { }
        }
    }

    private interface IRfcommIo
    {
        int Read(byte[] buffer);
        void Write(byte[] data);
        void Close();
    }

    private sealed class StreamIo : IRfcommIo
    {
        private readonly NetworkStream _stream;
        private readonly BluetoothClient _client;

        public StreamIo(NetworkStream stream, BluetoothClient client)
        {
            _stream = stream;
            _client = client;
        }

        public int Read(byte[] buffer) => _stream.Read(buffer, 0, buffer.Length);

        public void Write(byte[] data)
        {
            _stream.Write(data, 0, data.Length);
            // 控制和认证都是短请求、短应答。每帧写完就刷新，手机收到应答后才会继续。
            _stream.Flush();
        }

        public void Close()
        {
            try { _stream.Close(); } catch { }
            try { _client.Close(); } catch { }
        }
    }

    private sealed class RawIo : IRfcommIo
    {
        private IntPtr _socket;

        public RawIo(IntPtr socket) => _socket = socket;

        public int Read(byte[] buffer)
        {
            var handle = _socket;
            if (handle == IntPtr.Zero) return 0;
            var n = RawBluetooth.recv(handle, buffer, buffer.Length, 0);
            if (n < 0) throw new SocketException(Marshal.GetLastPInvokeError());
            return n;
        }

        public void Write(byte[] data)
        {
            var handle = _socket;
            if (handle == IntPtr.Zero) throw new IOException("连接已关闭");
            var offset = 0;
            while (offset < data.Length)
            {
                var chunk = new byte[data.Length - offset];
                Buffer.BlockCopy(data, offset, chunk, 0, chunk.Length);
                var n = RawBluetooth.send(handle, chunk, chunk.Length, 0);
                if (n <= 0) throw new IOException("蓝牙发送失败");
                offset += n;
            }
        }

        public void Close()
        {
            var handle = Interlocked.Exchange(ref _socket, IntPtr.Zero);
            if (handle != IntPtr.Zero) RawBluetooth.closesocket(handle);
        }
    }

    private sealed class RfcommConnection
    {
        private readonly int _id;
        private readonly IRfcommIo _io;
        private readonly Action<int, byte[]> _onData;
        private readonly Action<int> _onClosed;
        private readonly Action<int, string> _onError;
        private readonly Action<string> _log;
        private readonly BlockingCollection<byte[]> _queue = new(new ConcurrentQueue<byte[]>(), 256);
        private volatile bool _closed;

        public RfcommConnection(
            int id,
            IRfcommIo io,
            Action<int, byte[]> onData,
            Action<int> onClosed,
            Action<int, string> onError,
            Action<string> log)
        {
            _id = id;
            _io = io;
            _onData = onData;
            _onClosed = onClosed;
            _onError = onError;
            _log = log;
        }

        public void Start()
        {
            new Thread(ReadLoop) { IsBackground = true, Name = "OpenHC-BtRead" }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "OpenHC-BtWrite" }.Start();
        }

        public void Write(byte[] data)
        {
            if (_closed) return;
            try { _queue.TryAdd(data); } catch { }
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            try { _queue.CompleteAdding(); } catch { }
            try { _io.Close(); } catch { }
        }

        private void ReadLoop()
        {
            var buffer = new byte[8192];
            try
            {
                while (!_closed)
                {
                    var n = _io.Read(buffer);
                    if (n <= 0) break;
                    var copy = new byte[n];
                    Buffer.BlockCopy(buffer, 0, copy, 0, n);
                    _log($"RFCOMM 读取完成 id={_id}，{n} 字节");
                    _onData(_id, copy);
                }
                if (!_closed)
                {
                    _closed = true;
                    _onClosed(_id);
                }
            }
            catch (Exception e)
            {
                if (!_closed)
                {
                    _closed = true;
                    _onError(_id, "蓝牙连接读失败：" + e.Message);
                }
            }
            finally
            {
                try { _queue.CompleteAdding(); } catch { }
                try { _io.Close(); } catch { }
            }
        }

        private void WriteLoop()
        {
            try
            {
                foreach (var data in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        _io.Write(data);
                        _log($"RFCOMM 写入完成 id={_id}，{data.Length} 字节");
                    }
                    catch (Exception e)
                    {
                        if (!_closed)
                        {
                            _closed = true;
                            _onError(_id, "蓝牙连接写失败：" + e.Message);
                        }
                        try { _io.Close(); } catch { }
                        return;
                    }
                }
            }
            catch
            {
            }
        }
    }

    // ------------------------------------------------------------ 原生 Winsock RFCOMM（认证子通道）

    internal sealed class RawListener
    {
        private IntPtr _socket = new(-1);
        public int Channel { get; private set; }
        public Thread? Thread { get; set; }
        public volatile bool Closed;

        public RawListener(int minChannel, int maxChannel)
        {
            for (var channel = minChannel; channel <= maxChannel; channel++)
            {
                var socket = RawBluetooth.socket(RawBluetooth.AF_BTH, RawBluetooth.SOCK_STREAM, RawBluetooth.BTHPROTO_RFCOMM);
                if (socket == new IntPtr(-1) || socket == IntPtr.Zero) continue;
                var name = RawBluetooth.Address(0, Guid.Empty, (uint)channel);
                if (RawBluetooth.bind(socket, name, name.Length) == 0 && RawBluetooth.listen(socket, 1) == 0)
                {
                    RawBluetooth.AllowNullAuthentication(socket);
                    _socket = socket;
                    Channel = channel;
                    return;
                }
                RawBluetooth.closesocket(socket);
            }
            throw new IOException("没有空闲的 RFCOMM 通道（6～30）");
        }

        public IntPtr Accept()
        {
            while (!Closed)
            {
                var client = RawBluetooth.accept(_socket, IntPtr.Zero, IntPtr.Zero);
                if (client != new IntPtr(-1) && client != IntPtr.Zero) return client;
                if (Closed) break;
                Thread.Sleep(50);
            }
            return IntPtr.Zero;
        }

        public static string PeerAddress(IntPtr client)
        {
            var name = new byte[30];
            var length = 30;
            if (RawBluetooth.getpeername(client, name, ref length) != 0) return "00:00:00:00:00:00";
            var address = BinaryPrimitives.ReadUInt64LittleEndian(name.AsSpan(2, 8));
            return FormatBluetooth(address);
        }

        public void Close()
        {
            Closed = true;
            var socket = Interlocked.Exchange(ref _socket, new IntPtr(-1));
            if (socket != new IntPtr(-1)) RawBluetooth.closesocket(socket);
        }
    }

    internal static class RawBluetooth
    {
        public const int AF_BTH = 32;
        public const int SOCK_STREAM = 1;
        public const int BTHPROTO_RFCOMM = 3;
        public const int SO_BTH_AUTHENTICATE = unchecked((int)0x80000001);
        public const int SO_BTH_ENCRYPT = 0x00000002;

        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int setsockopt(IntPtr socket, int level, int optname, ref int optval, int optlen);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int WSAStartup(ushort version, IntPtr data);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern IntPtr socket(int af, int type, int protocol);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int bind(IntPtr socket, byte[] name, int namelen);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int listen(IntPtr socket, int backlog);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern IntPtr accept(IntPtr socket, IntPtr addr, IntPtr addrlen);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int getpeername(IntPtr socket, byte[] name, ref int namelen);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int recv(IntPtr socket, byte[] buffer, int length, int flags);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int send(IntPtr socket, byte[] buffer, int length, int flags);
        [DllImport("ws2_32.dll", SetLastError = true)]
        public static extern int closesocket(IntPtr socket);

        static RawBluetooth()
        {
            var data = Marshal.AllocHGlobal(512);
            try
            {
                WSAStartup(0x202, data);
            }
            finally
            {
                Marshal.FreeHGlobal(data);
            }
        }

        /// <summary>和上游车机服务一致：不要求蓝牙配对认证、不做蓝牙层加密；安全由应用层认证负责。</summary>
        public static void AllowNullAuthentication(IntPtr socket)
        {
            var disabled = 0;
            setsockopt(socket, BTHPROTO_RFCOMM, SO_BTH_AUTHENTICATE, ref disabled, sizeof(int));
            setsockopt(socket, BTHPROTO_RFCOMM, SO_BTH_ENCRYPT, ref disabled, sizeof(int));
        }

        /// <summary>构造 packed（30 字节）的 SOCKADDR_BTH；Windows 蓝牙栈按这个布局解析。</summary>
        public static byte[] Address(ulong btAddr, Guid serviceClassId, uint port)
        {
            var name = new byte[30];
            BinaryPrimitives.WriteUInt16LittleEndian(name.AsSpan(0, 2), AF_BTH);
            BinaryPrimitives.WriteUInt64LittleEndian(name.AsSpan(2, 8), btAddr);
            serviceClassId.ToByteArray().CopyTo(name, 10);
            BinaryPrimitives.WriteUInt32LittleEndian(name.AsSpan(26, 4), port);
            return name;
        }
    }
}
