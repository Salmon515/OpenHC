package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.hisight.AccessUnitSink
import io.github.gcbond.openhc.core.hisight.HiSightInput
import io.github.gcbond.openhc.core.session.ReceiverConfig
import io.github.gcbond.openhc.core.session.ReceiverSession
import io.github.gcbond.openhc.core.session.SessionEvent
import io.github.gcbond.openhc.core.session.SocketRunner

/**
 * 桌面版一次有线连接。C# 侧只做三件事：
 * 1. 监听 [DesktopListener.onControlListening] 后把 [DesktopConfig.carInfo] 经 USB 发给手机；
 * 2. 等 Windows 的 UsbNcm 网卡就绪、把 IP 配成 [DesktopConfig.localIp]；
 * 3. 把鼠标/触摸事件交给 [pointerDown] / [pointerMove] / [pointerUp]。
 *
 * 协议、认证、保活、投屏协商、输入封包全部由 core:* 完成，本类只负责接线。
 *
 * 线程：除了 pointer 系列方法和 setViewport 在 UI 线程调用外，其余方法可以在任意线程调用；
 * [DesktopListener] 的回调在协议线程上，不要阻塞。
 */
class DesktopSession(
    private val config: DesktopConfig,
    private val trustPersistence: TrustPersistence,
    private val listener: DesktopListener,
) {
    private val trustStore = DesktopTrustStore(trustPersistence)

    private val receiverConfig: ReceiverConfig = ReceiverConfig(
        identity = config.identity,
        bluetoothAddress = config.bluetoothAddress.ifBlank { null },
        localIp = config.localIp,
        controlPort = config.controlPort,
        display = config.displaySettings(),
        authEnvelopeVersion = config.identity.authEnvelopeVersion,
        trustStore = trustStore,
        touchInput = config.touchInput,
        keyInput = config.keyInput,
        mediaKeyInput = config.mediaKeyInput,
    )

    private val receiver: ReceiverSession = ReceiverSession(
        receiverConfig,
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
                // 视频出口自己出错（例如 C# 队列满了）不应该结束会话。
                listener.onLog("视频帧回调出错：${e.javaClass.simpleName}: ${e.message}")
            }
        },
    )

    private val runner: SocketRunner = SocketRunner(
        receiver,
        { event -> handleEvent(event) },
        SocketRunner.Options(log = { message -> listener.onLog("[执行器] $message") }),
    )

    // ---------------------------------------------------------------- 输入状态（只在 UI 线程）

    private val touch = DesktopTouchState { input -> runner.submit { _ -> receiver.sendInput(input) } }

    /** 手机在 SETUP 里声明了收触摸。 */
    @Volatile
    private var touchNegotiated = false

    /** PLAY 已被接受（此前回控连接还没就绪，发了也会被静默丢弃）。 */
    @Volatile
    private var touchReady = false

    /** 手机声明了收物理按键。 */
    @Volatile
    private var keyNegotiated = false

    @Volatile
    private var started = false

    fun start() {
        check(!started) { "会话只能启动一次" }
        started = true
        runner.start()
    }

    /** 请求结束（不阻塞）。 */
    fun stop() {
        if (started) runner.stop()
    }

    /** 按协议收尾并等线程退出（最多约 3 秒）。阻塞，建议在后台线程调用。 */
    fun close() {
        if (started) runner.close()
    }

    fun isStarted(): Boolean = started

    fun peerCount(): Int = trustStore.peerCount()

    fun clearTrust(): Boolean = trustStore.clear()

    fun identitySummary(): String = config.identitySummary()

    // ---------------------------------------------------------------- 输入

    /**
     * 更新显示区域尺寸（DIP/像素都行，只要和指针坐标同一单位）与视频像素尺寸。
     * C# 在视图尺寸变化、解码器报告实际尺寸时调用；画面是等比缩放居中，换算是纯逻辑。
     */
    fun setViewport(viewWidth: Int, viewHeight: Int, videoWidth: Int, videoHeight: Int) {
        touch.setViewport(viewWidth, viewHeight, videoWidth, videoHeight)
    }

    fun pointerDown(pointerId: Int, x: Float, y: Float) = touch.down(pointerId, x, y)

    /** [ids]、[xs]、[ys] 是当前全部按着的指针（C# 每次移动都交完整快照）。 */
    fun pointerMove(ids: IntArray, xs: FloatArray, ys: FloatArray) = touch.move(ids, xs, ys)

    fun pointerUp(pointerId: Int, x: Float, y: Float) = touch.up(pointerId, x, y)

    fun pointerCancel() = touch.cancel()

    fun keyDown(keyCode: Int, metaState: Long) {
        if (!keyNegotiated) return
        submitInput(HiSightInput.Key(HiSightInput.Key.Action.DOWN, keyCode, metaState))
    }

    fun keyUp(keyCode: Int, metaState: Long) {
        if (!keyNegotiated) return
        submitInput(HiSightInput.Key(HiSightInput.Key.Action.UP, keyCode, metaState))
    }

    private fun submitInput(input: HiSightInput) {
        runner.submit { _ -> receiver.sendInput(input) }
    }

    // ---------------------------------------------------------------- 事件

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
