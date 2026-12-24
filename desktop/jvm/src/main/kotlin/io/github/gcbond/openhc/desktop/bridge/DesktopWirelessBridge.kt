package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.common.identity.IdentityAssets
import io.github.gcbond.openhc.core.dmsdp.audio.AudioCodec
import io.github.gcbond.openhc.core.dmsdp.audio.AudioEvent
import io.github.gcbond.openhc.core.dmsdp.audio.AudioPacket
import io.github.gcbond.openhc.core.dmsdp.audio.AudioStreamListener
import io.github.gcbond.openhc.core.dmsdp.audio.AudioTransport
import io.github.gcbond.openhc.core.dmsdp.audio.MicEvent
import io.github.gcbond.openhc.core.dmsdp.audio.MicStreamListener
import io.github.gcbond.openhc.core.hisight.AccessUnitSink
import io.github.gcbond.openhc.core.hisight.HiSightInput
import io.github.gcbond.openhc.core.nearby.BleAdvertisement
import io.github.gcbond.openhc.core.nearby.NearbySession
import io.github.gcbond.openhc.core.nearby.PairingQrCode
import io.github.gcbond.openhc.core.nearby.WifiMode
import io.github.gcbond.openhc.core.session.AudioSettings
import io.github.gcbond.openhc.core.session.MicSettings
import io.github.gcbond.openhc.core.session.WirelessTimeouts
import io.github.gcbond.openhc.core.session.DisplaySettings
import io.github.gcbond.openhc.core.session.SessionEvent
import io.github.gcbond.openhc.core.session.SessionOutput
import io.github.gcbond.openhc.core.session.SocketRunner
import io.github.gcbond.openhc.core.session.WifiNetwork
import io.github.gcbond.openhc.core.session.WirelessAction
import io.github.gcbond.openhc.core.session.WirelessEvent
import io.github.gcbond.openhc.core.session.WirelessOutput
import io.github.gcbond.openhc.core.session.WirelessReceiverConfig
import io.github.gcbond.openhc.core.session.WirelessReceiverSession
import io.github.gcbond.openhc.core.session.WirelessRunnerBridge
import java.util.concurrent.atomic.AtomicInteger

/** 无线会话特有的事件，和 [DesktopListener] 的公共事件一起交给 C#。 */
interface DesktopWirelessListener : DesktopListener {
    /** 蓝牙控制监听已开好：显示二维码和 6 位连接码。 */
    fun onWirelessPairingReady(qrCode: String, pinCode: String)

    fun onWirelessPhoneBluetoothConnected(address: String)
    fun onWirelessHandshakeCompleted(encrypted: Boolean)
    fun onWirelessDataChannelNegotiated(frequencyMhz: Int)
    fun onWirelessWifiNetworkReady(frequencyMhz: Int)
    fun onWirelessConnectionInfoSent(port: Int, phoneMac: String, channel: Int)
    fun onWirelessAwaitingPhone(status: Int)

    /** 电脑要播放的 PCM 声音；[data] 是本次载荷的副本。 */
    fun onAudioPacket(
        data: ByteArray,
        sampleRate: Int,
        channels: Int,
        bitsPerSample: Int,
        codec: String,
        byteOrder: String,
        route: String,
    )

    /** 音频数据会话的状态和诊断。 */
    fun onAudioEvent(message: String)

    /** 手机开始/改变麦克风采集：电脑按参数开麦。 */
    fun onMicStarted(sampleRate: Int, channels: Int, codec: String)

    fun onMicStopped()

    fun onMicEvent(message: String)

    /** 无线会话结束，只出现一次，总在最后。 */
    fun onWirelessEnded(reason: String)
}

/**
 * 平台层要做的蓝牙/WiFi 动作。C# 实现后交给 [DesktopWirelessSession]；
 * 结果通过 [DesktopWirelessSession] 的 onRfcomm 系列和 onWifi 系列方法交回。
 * 这些方法在协议线程上调用，**不要阻塞**。
 */
interface DesktopWirelessPlatform {
    fun listenRfcomm(id: Int, uuid: String, acceptId: Int, needChannelNumber: Boolean, serviceName: String)
    fun connectRfcomm(id: Int, address: String, uuid: String, channel: Int)
    fun writeRfcomm(id: Int, data: ByteArray)
    fun closeRfcomm(id: Int)
    fun startBleDiscovery(serviceUuid: String, serviceData: ByteArray)
    fun stopBleDiscovery()
    fun startWifi(id: Int)
    fun stopWifi(id: Int)
}

/**
 * 无线连接的配置。和有线不同，蓝牙地址必须是电脑蓝牙适配器的**真实**公共地址：
 * 二维码里的地址、deviceId 和手机回连都靠它。
 */
class DesktopWirelessConfig(
    identityJson: String,
    bluetoothAddress: String,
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
    audioEnabled: Boolean = false,
    displayName: String = "OpenHC",
    micEnabled: Boolean = false,
) {
    val identity: IdentityAssets = IdentityAssets.parse(identityJson)
    val bluetoothAddress: String = bluetoothAddress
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
    val audioEnabled: Boolean = audioEnabled
    val displayName: String = displayName
    val micEnabled: Boolean = micEnabled

    init {
        require(BluetoothPattern.matches(bluetoothAddress)) { "蓝牙地址必须是 AA:BB:CC:DD:EE:FF" }
        require(width > 0 && height > 0) { "画布宽高必须为正" }
        require(fps in 1..120) { "帧率必须在 1～120 之间" }
        require(dpi > 0) { "DPI 必须为正" }
        require(density > 0) { "缩放比例必须为正" }
        require(gop == 0 || gop in 1..600) { "GOP 必须在 1～600 之间（0 表示不声明）" }
        require(bitrate == 0 || bitrate > 0) { "码率必须为正（0 表示不声明）" }
    }

    fun deviceId(): String = NearbySession.deviceId(identity.host, bluetoothAddress)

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

    private companion object {
        val BluetoothPattern = Regex("^[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}$")
    }
}

/**
 * 桌面版一次无线连接：蓝牙控制/认证由平台层做，WiFi 阶段复用与有线相同的设备会话和投屏。
 * C# 平台通过 [DesktopWirelessPlatform] 执行蓝牙/WiFi 动作，再把结果交回本类。
 */
class DesktopWirelessSession(
    private val config: DesktopWirelessConfig,
    private val trustPersistence: TrustPersistence,
    private val listener: DesktopWirelessListener,
    private val platform: DesktopWirelessPlatform,
) {
    private companion object {
        val discoverySequence = AtomicInteger()
    }

    private val trustStore = DesktopTrustStore(trustPersistence)

    private val audioListener = object : AudioStreamListener {
        override fun onAudioEvent(event: AudioEvent) {
            try {
                listener.onAudioEvent(event.toString())
            } catch (e: Throwable) {
                listener.onLog("音频事件回调出错：${e.javaClass.simpleName}: ${e.message}")
            }
        }

        override fun onAudioPacket(packet: AudioPacket) {
            if (!packet.playable) return
            try {
                listener.onAudioPacket(
                    packet.copyPayload(),
                    packet.stream.sampleRate,
                    packet.stream.channels,
                    packet.stream.bitsPerSample,
                    packet.codec.name,
                    packet.byteOrder.name,
                    packet.route.name,
                )
            } catch (e: Throwable) {
                listener.onLog("音频包回调出错：${e.javaClass.simpleName}: ${e.message}")
            }
        }
    }

    private val micListener = object : MicStreamListener {
        override fun onMicEvent(event: MicEvent) {
            try {
                when (event) {
                    is MicEvent.Started ->
                        listener.onMicStarted(event.parameters.sampleRate, event.parameters.channels, event.parameters.codec.name)
                    is MicEvent.ParametersChanged ->
                        listener.onMicStarted(event.parameters.sampleRate, event.parameters.channels, event.parameters.codec.name)
                    is MicEvent.Stopped -> listener.onMicStopped()
                    else -> listener.onMicEvent(event.toString())
                }
            } catch (e: Throwable) {
                listener.onLog("麦克风事件回调出错：${e.javaClass.simpleName}: ${e.message}")
            }
        }
    }

    private val wirelessConfig = WirelessReceiverConfig(
        identity = config.identity,
        bluetoothAddress = config.bluetoothAddress,
        display = config.displaySettings(),
        trustStore = trustStore,
        supportsUsb = true,
        touchInput = config.touchInput,
        keyInput = config.keyInput,
        mediaKeyInput = config.mediaKeyInput,
        audio = if (config.audioEnabled) {
            AudioSettings(transport = AudioTransport.TCP, codec = AudioCodec.PCM, multiBus = false)
        } else {
            null
        },
        mic = if (config.micEnabled) MicSettings() else null,
        timeouts = WirelessTimeouts(phoneJoinMillis = 40_000),
    )

    private val wirelessSession = WirelessReceiverSession(
        wirelessConfig,
        AccessUnitSink { unit ->
            try {
                val data = unit.copyBytes()
                val keyFrame = try {
                    unit.nalTypes().any { it == 5 }
                } catch (e: RuntimeException) {
                    false
                }
                listener.onVideoFrame(data, unit.presentationTimeUs, keyFrame)
            } catch (e: Throwable) {
                listener.onLog("视频帧回调出错：${e.javaClass.simpleName}: ${e.message}")
            }
        },
        audioListener,
        micListener,
    )

    private val bridge = WirelessRunnerBridge(wirelessSession) { output -> dispatchPlatform(output) }

    private val runner = SocketRunner(
        bridge,
        { event -> handleEvent(event) },
        SocketRunner.Options(log = { message -> listener.onLog("[执行器] $message") }),
    )

    private val touch = DesktopTouchState { input -> runner.submit { _ -> bridge.sendInput(input) } }

    init {
        bridge.attach(runner)
    }

    // ---------------------------------------------------------------- 生命周期

    @Volatile
    private var started = false

    private var touchNegotiated = false
    private var touchReady = false

    @Volatile
    private var keyNegotiated = false

    fun start() {
        check(!started) { "会话只能启动一次" }
        started = true
        runner.start()
    }

    fun stop() {
        if (started) runner.stop()
    }

    fun close() {
        if (started) runner.close()
    }

    fun peerCount(): Int = trustStore.peerCount()

    fun clearTrust(): Boolean = trustStore.clear()

    fun identitySummary(): String = config.identitySummary()

    // ---------------------------------------------------------------- 输入

    fun setViewport(viewWidth: Int, viewHeight: Int, videoWidth: Int, videoHeight: Int) {
        touch.setViewport(viewWidth, viewHeight, videoWidth, videoHeight)
    }

    fun pointerDown(pointerId: Int, x: Float, y: Float) = touch.down(pointerId, x, y)

    fun pointerMove(ids: IntArray, xs: FloatArray, ys: FloatArray) = touch.move(ids, xs, ys)

    fun pointerUp(pointerId: Int, x: Float, y: Float) = touch.up(pointerId, x, y)

    fun pointerCancel() = touch.cancel()

    fun keyDown(keyCode: Int, metaState: Long) {
        if (!keyNegotiated) return
        runner.submit { _ -> bridge.sendInput(HiSightInput.Key(HiSightInput.Key.Action.DOWN, keyCode, metaState)) }
    }

    fun keyUp(keyCode: Int, metaState: Long) {
        if (!keyNegotiated) return
        runner.submit { _ -> bridge.sendInput(HiSightInput.Key(HiSightInput.Key.Action.UP, keyCode, metaState)) }
    }

    /** 电脑麦克风采到的一块 PCM；任意线程调用，内部复制后交给协议线程。 */
    fun sendMicAudio(data: ByteArray) {
        if (!started || data.isEmpty()) return
        val copy = data.copyOf()
        runner.submit { now -> bridge.sendMicAudio(copy, now) }
    }

    // ---------------------------------------------------------------- 平台结果交回（任意线程）

    fun onRfcommListening(id: Int, channel: Int) =
        runner.submit { now -> bridge.onListening(id, channel, now) }

    fun onRfcommAccepted(id: Int, address: String) =
        runner.submit { now -> bridge.onAccepted(id, address, now) }

    fun onRfcommConnected(id: Int) =
        runner.submit { now -> bridge.onConnected(id, now) }

    fun onRfcommData(id: Int, data: ByteArray) =
        runner.submit { now -> bridge.onData(id, data, 0, data.size, now) }

    fun onRfcommClosed(id: Int) =
        runner.submit { now -> bridge.onClosed(id, now) }

    fun onRfcommError(id: Int, message: String) =
        runner.submit { now -> bridge.onIoError(id, message, now) }

    fun onWifiReady(
        id: Int,
        localIp: String,
        ssid: String,
        bssid: String,
        passphrase: String,
        frequencyMhz: Int,
    ) = runner.submit { now ->
        bridge.onWifiNetworkReady(
            id,
            WifiNetwork(localIp, ssid, bssid, passphrase, frequencyMhz, WifiMode.HOTSPOT),
            now,
        )
    }

    fun onWifiError(id: Int, message: String) =
        runner.submit { now -> bridge.onIoError(id, message, now) }

    fun onWifiClosed(id: Int) =
        runner.submit { now -> bridge.onClosed(id, now) }

    // ---------------------------------------------------------------- 平台输出 / 会话事件

    private fun dispatchPlatform(output: WirelessOutput) {
        when (output) {
            is WirelessOutput.Common -> Unit
            is WirelessAction.ListenRfcomm -> platform.listenRfcomm(
                output.id, output.uuid.toString(), output.acceptId, output.needChannelNumber, config.displayName,
            )
            is WirelessAction.ConnectRfcomm -> platform.connectRfcomm(
                output.id, output.address, output.uuid.toString(), output.rfcommChannel ?: 0,
            )
            is WirelessAction.RfcommWrite -> platform.writeRfcomm(output.id, output.bytes)
            is WirelessAction.RfcommClose -> platform.closeRfcomm(output.id)
            is WirelessAction.StartWifiNetwork -> platform.startWifi(output.id)
            is WirelessAction.StopWifiNetwork -> platform.stopWifi(output.id)

            is WirelessEvent.PairingReady -> {
                platform.startBleDiscovery(
                    BleAdvertisement.SERVICE_DATA_UUID.toString(),
                    BleAdvertisement.payload(config.identity.host, discoverySequence.getAndIncrement() and 0xff),
                )
                // 二维码里的 devicename 是手机弹窗显示的车机名；桌面版用电脑名，身份/车型编号保持不变。
                val qrCode = try {
                    PairingQrCode.build(
                        config.identity.host,
                        config.bluetoothAddress,
                        output.pinCode,
                        supportsUsb = true,
                        deviceName = config.displayName,
                    )
                } catch (e: RuntimeException) {
                    output.qrCode
                }
                listener.onPinCode(output.pinCode)
                listener.onWirelessPairingReady(qrCode, output.pinCode)
            }
            is WirelessEvent.PhoneBluetoothConnected -> {
                platform.stopBleDiscovery()
                listener.onWirelessPhoneBluetoothConnected(output.address)
            }
            is WirelessEvent.BluetoothHandshakeCompleted -> listener.onWirelessHandshakeCompleted(output.encrypted)
            is WirelessEvent.DataChannelNegotiated -> listener.onWirelessDataChannelNegotiated(output.frequencyMhz)
            is WirelessEvent.WifiNetworkReady -> listener.onWirelessWifiNetworkReady(output.frequencyMhz)
            is WirelessEvent.ConnectionInfoSent ->
                listener.onWirelessConnectionInfoSent(output.port, output.phoneMac, output.channel ?: 0)
            is WirelessEvent.ReconnectAwaitingPhone -> listener.onWirelessAwaitingPhone(output.status)
            is WirelessEvent.Ended -> {
                platform.stopBleDiscovery()
                touch.enabled = false
                listener.onWirelessEnded(output.reason.toString())
            }
        }
    }

    private fun handleEvent(event: SessionEvent) {
        when (event) {
            is SessionEvent.ControlListening -> listener.onControlListening(event.port)

            is SessionEvent.PhoneConnected -> listener.onPhoneConnected(event.phoneIp)

            is SessionEvent.ControlHandshakeCompleted -> listener.onHandshakeCompleted(event.encrypted)

            is SessionEvent.AuthStarted -> listener.onAuthStarted(event.mode.name)

            is SessionEvent.ShowPinCode -> listener.onPinCode(event.pinCode)

            is SessionEvent.Authenticated -> listener.onAuthenticated(event.mode.name)

            is SessionEvent.DeviceSessionReady -> listener.onDeviceSessionReady(event.keepAlive.toString())

            is SessionEvent.ProjectionRequested -> listener.onProjectionRequested(event.port)

            is SessionEvent.VideoNegotiated -> {
                val video = event.video
                touchNegotiated = config.touchInput && video.touchInput
                touchReady = touchReady && touchNegotiated
                touch.enabled = touchNegotiated && touchReady
                keyNegotiated = config.keyInput && video.keyInput
                listener.onVideoNegotiated(video.width, video.height, video.fps, touchNegotiated, keyNegotiated)
            }

            SessionEvent.PlayAccepted -> {
                touchReady = true
                touch.enabled = touchNegotiated
                listener.onPlayAccepted()
            }

            is SessionEvent.VideoStarted -> listener.onVideoStarted()

            SessionEvent.ProjectionPaused -> listener.onProjectionPaused()

            is SessionEvent.Diagnostic -> listener.onDiagnostic(event.layer.name, event.message)

            is SessionEvent.Ended -> {
                touchReady = false
                touchNegotiated = false
                touch.enabled = false
                listener.onEnded(event.reason.toString())
            }

            else -> listener.onLog("事件：$event")
        }
    }
}
