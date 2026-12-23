package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.common.identity.IdentityAssets
import io.github.gcbond.openhc.core.nearby.NearbySession
import io.github.gcbond.openhc.core.session.DisplaySettings

/**
 * 桌面版给 C# 的会话事件出口。所有方法都在协议线程上调用，**不要阻塞**：
 * 要更新界面请自己切到 UI 线程，视频帧要自己排队。
 */
interface DesktopListener {
    fun onLog(message: String)

    /** 控制监听已开好，现在可以经 USB 把 carInfo 发给手机。 */
    fun onControlListening(port: Int)

    fun onPhoneConnected(phoneIp: String)
    fun onHandshakeCompleted(encrypted: Boolean)
    fun onAuthStarted(mode: String)

    /** 首次配对：把 6 位连接码显示给用户。 */
    fun onPinCode(pinCode: String)

    fun onAuthenticated(mode: String)
    fun onDeviceSessionReady(keepAlive: String)
    fun onProjectionRequested(port: Int)

    /** 投屏参数协商完成。`touchInput` 为 true 且收到 onPlayAccepted 之后才可以发触摸。 */
    fun onVideoNegotiated(width: Int, height: Int, fps: Int, touchInput: Boolean, keyInput: Boolean)

    fun onPlayAccepted()
    fun onVideoStarted()
    fun onProjectionPaused()
    fun onDiagnostic(layer: String, message: String)

    /** 会话结束，只出现一次，总在最后。 */
    fun onEnded(reason: String)

    /**
     * 一帧 H.264（Annex-B，缓冲区已经是副本，可以直接跨线程用）。
     * [ptsMicros] 是手机的显示时间戳；[keyFrame] 表示含 IDR。
     */
    fun onVideoFrame(data: ByteArray, ptsMicros: Long, keyFrame: Boolean)
}

/**
 * 信任库的落盘接口，由 C# 实现（可用 DPAPI 加密）。
 * 返回值用布尔而不是抛异常，避免 IKVM 把 .NET 异常包成 Java 异常后丢失信息。
 */
interface TrustPersistence {
    /** 读取信任库字节；没有时返回 null。 */
    fun load(): ByteArray?

    /** 原子写入，成功返回 true。 */
    fun save(data: ByteArray): Boolean

    /** 删除信任库，成功返回 true。 */
    fun clear(): Boolean
}

/**
 * 桌面版一次连接的配置。身份资产来自与安卓版相同格式的 `openhc-identity.json`。
 *
 * 参数都刻意用基本类型，方便 C# 直接构造；`gop`、`bitrate` 传 0 表示不声明。
 */
class DesktopConfig(
    identityJson: String,
    bluetoothAddress: String,
    localIp: String,
    controlPort: Int,
    width: Int,
    height: Int,
    fps: Int,
    dpi: Int,
    density: Double,
    gop: Int,
    bitrate: Int,
    touchInput: Boolean,
    keyInput: Boolean,
    mediaKeyInput: Boolean,
) {
    /** 解析好的身份资产；解析失败时构造直接抛 IllegalArgumentException。 */
    val identity: IdentityAssets = IdentityAssets.parse(identityJson)

    /** 空串表示取不到蓝牙地址，与安卓版传 null 等价。 */
    val bluetoothAddress: String = bluetoothAddress
    val localIp: String = localIp
    val controlPort: Int = controlPort
    val width: Int = width
    val height: Int = height
    val fps: Int = fps
    val dpi: Int = dpi
    val density: Double = density
    val gop: Int = gop
    val bitrate: Int = bitrate
    val touchInput: Boolean = touchInput
    val keyInput: Boolean = keyInput
    val mediaKeyInput: Boolean = mediaKeyInput

    init {
        require(controlPort in 1..65535) { "控制端口必须在 1～65535 之间" }
        require(localIp.length == 14) { "车机 IPv4 必须正好 14 个字符，例如 192.168.66.150" }
        require(width > 0 && height > 0) { "画布宽高必须为正" }
        require(fps in 1..120) { "帧率必须在 1～120 之间" }
        require(dpi > 0) { "DPI 必须为正" }
        require(density > 0) { "缩放比例必须为正" }
        require(gop == 0 || gop in 1..600) { "GOP 必须在 1～600 之间（0 表示不声明）" }
        require(bitrate == 0 || bitrate > 0) { "码率必须为正（0 表示不声明）" }
    }

    /** 91 字节 carInfo，经 USB 控制传输发给手机。 */
    fun carInfo(): ByteArray = NearbySession.carInfo(identity.host, bluetoothAddress.ifBlank { null }, localIp, controlPort)

    /** 本机 deviceId；换车型或蓝牙地址就是另一台车，手机会要求重新配对。 */
    fun deviceId(): String = NearbySession.deviceId(identity.host, bluetoothAddress.ifBlank { null })

    fun identitySummary(): String =
        "${identity.host.brand} / ${identity.host.deviceName} / 车型 ${identity.host.fullModel}"

    fun displaySettings(): DisplaySettings = DisplaySettings(
        width = width,
        height = height,
        fps = fps,
        dpi = dpi,
        density = density,
        gop = if (gop == 0) null else gop,
        bitrate = if (bitrate == 0) null else bitrate,
    )
}
