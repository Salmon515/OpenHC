using System.Security.Cryptography;
using io.github.gcbond.openhc.desktop.bridge;

namespace OpenHC.Core;

/// <summary>
/// Kotlin 协议核心的 C# 门面。协议、认证、保活、投屏协商都在 IKVM 转出来的程序集里，
/// 这里只负责构造配置、转发事件和把 UI 的指针事件交给桥接层。
/// </summary>
public sealed class SessionHost : ISessionHost, DesktopListener, TrustPersistence
{
    private readonly DesktopConfig _config;
    private readonly DesktopSession _session;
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

    public SessionHost(SessionOptions options)
    {
        _trustFile = options.TrustFile;
        _config = new DesktopConfig(
            options.IdentityJson,
            options.BluetoothAddress,
            options.LocalIp,
            options.ControlPort,
            options.Width,
            options.Height,
            options.Fps,
            options.Dpi,
            options.Density,
            options.Gop,
            options.Bitrate,
            options.Touch,
            options.KeyInput,
            options.MediaKeyInput);
        _session = new DesktopSession(_config, this, this);
    }

    public byte[] CarInfo => _config.carInfo();
    public string IdentitySummary => _config.identitySummary();
    public string DeviceId => _config.deviceId();
    public int ControlPort => _config.getControlPort();

    /// <summary>开发自检：在 .NET 里跑一遍认证用的密码原语。</summary>
    public static string CryptoSelfCheck() => DesktopSelfCheckKt.cryptoCheck();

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

    // ------------------------------------------------------------ DesktopListener（协议线程）
    // 事件订阅者抛异常不能把协议线程带崩。

    public void onLog(string message) => Emit(Log, message);

    public void onControlListening(int port) => Emit(ControlListening, port);

    public void onPhoneConnected(string phoneIp) => Emit(PhoneConnected, phoneIp);

    public void onHandshakeCompleted(bool encrypted) => Emit(HandshakeCompleted, encrypted);

    public void onAuthStarted(string mode) => Emit(AuthStarted, mode);

    public void onPinCode(string pinCode) => Emit(PinCode, pinCode);

    public void onAuthenticated(string mode) => Emit(Authenticated, mode);

    public void onDeviceSessionReady(string keepAlive) => Emit(DeviceSessionReady, keepAlive);

    public void onProjectionRequested(int port) => Emit(ProjectionRequested, port);

    public void onVideoNegotiated(int width, int height, int fps, bool touchInput, bool keyInput) =>
        EmitVideoNegotiated(width, height, fps, touchInput, keyInput);

    public void onPlayAccepted() => Emit(PlayAccepted);

    public void onVideoStarted() => Emit(VideoStarted);

    public void onProjectionPaused() => Emit(ProjectionPaused);

    public void onDiagnostic(string layer, string message) => Emit2(Diagnostic, layer, message);

    public void onEnded(string reason) => Emit(Ended, reason);

    public void onVideoFrame(byte[] data, long ptsMicros, bool keyFrame)
    {
        try
        {
            VideoFrame?.Invoke(data, ptsMicros, keyFrame);
        }
        catch
        {
            // 视频消费者（解码队列）自己出错不应该结束会话。
        }
    }

    // ------------------------------------------------------------ TrustPersistence（DPAPI）

    public byte[] load() => TrustFileStore.Read(_trustFile)!;

    public bool save(byte[] data) => TrustFileStore.Write(_trustFile, data);

    public bool clear() => TrustFileStore.Delete(_trustFile);

    // ------------------------------------------------------------ helpers

    private static void Emit<T>(Action<T>? handler, T value)
    {
        try
        {
            handler?.Invoke(value);
        }
        catch
        {
            // 界面/日志订阅者出错不影响协议线程。
        }
    }

    private static void Emit(Action? handler)
    {
        try
        {
            handler?.Invoke();
        }
        catch
        {
        }
    }

    private static void Emit2(Action<string, string>? handler, string a, string b)
    {
        try
        {
            handler?.Invoke(a, b);
        }
        catch
        {
        }
    }

    private void EmitVideoNegotiated(int width, int height, int fps, bool touchInput, bool keyInput)
    {
        try
        {
            VideoNegotiated?.Invoke(width, height, fps, touchInput, keyInput);
        }
        catch
        {
        }
    }
}

/// <summary>
/// 信任库落盘：DPAPI（当前用户）加密后原子写入。文件里有本机长期 Ed25519 私钥。
/// </summary>
internal static class TrustFileStore
{
    private static readonly byte[] Entropy = "OpenHC.Desktop.TrustStore.v1"u8.ToArray();

    public static byte[]? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var encrypted = File.ReadAllBytes(path);
            return ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException e)
        {
            throw new IOException($"信任库解密失败（换过 Windows 用户？）：{e.Message}", e);
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new IOException($"读取信任库失败：{e.Message}", e);
        }
    }

    public static bool Write(string path, byte[] plain)
    {
        string? temp = null;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(encrypted, 0, encrypted.Length);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
            temp = null;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (temp != null)
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    public static bool Delete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
