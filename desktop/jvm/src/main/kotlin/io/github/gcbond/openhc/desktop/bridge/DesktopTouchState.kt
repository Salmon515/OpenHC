package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.hisight.HiSightInput
import io.github.gcbond.openhc.platform.media.TouchMapper
import io.github.gcbond.openhc.platform.media.VideoViewport

/**
 * 有线/无线共用的触摸状态：把 UI 线程的指针事件换算成 [HiSightInput.Touch]，通过 [send] 交给会话线程。
 * 坐标换算和快照规则在 [TouchMapper] 里；这里只维护“当前按着哪些指针”。
 *
 * 只在 UI 线程调用（[enabled] 由协议线程改，volatile）。
 */
internal class DesktopTouchState(private val send: (HiSightInput) -> Unit) {
    private val mapper = TouchMapper()
    private val active = LinkedHashMap<Int, Pair<Float, Float>>()
    private var viewWidth = 0
    private var viewHeight = 0
    private var videoWidth = 0
    private var videoHeight = 0

    @Volatile
    var enabled: Boolean = false

    fun setViewport(viewWidth: Int, viewHeight: Int, videoWidth: Int, videoHeight: Int) {
        if (viewWidth <= 0 || viewHeight <= 0 || videoWidth <= 0 || videoHeight <= 0) return
        if (viewWidth == this.viewWidth && viewHeight == this.viewHeight &&
            videoWidth == this.videoWidth && videoHeight == this.videoHeight
        ) {
            return
        }
        this.viewWidth = viewWidth
        this.viewHeight = viewHeight
        this.videoWidth = videoWidth
        this.videoHeight = videoHeight
        mapper.setViewport(VideoViewport(viewWidth, viewHeight, videoWidth, videoHeight)).forEach(send)
    }

    fun down(pointerId: Int, x: Float, y: Float) {
        if (!enabled) return
        val action = if (active.isEmpty()) TouchMapper.Action.DOWN else TouchMapper.Action.POINTER_DOWN
        active[pointerId] = x to y
        mapper.onEvent(
            action, pointerId, 1,
            intArrayOf(pointerId), floatArrayOf(x), floatArrayOf(y),
        ).forEach(send)
    }

    fun move(ids: IntArray, xs: FloatArray, ys: FloatArray) {
        if (!enabled || ids.isEmpty()) return
        for (i in ids.indices) {
            if (active.containsKey(ids[i])) active[ids[i]] = xs[i] to ys[i]
        }
        mapper.onEvent(TouchMapper.Action.MOVE, -1, ids.size, ids, xs, ys).forEach(send)
    }

    fun up(pointerId: Int, x: Float, y: Float) {
        if (!enabled) return
        if (!active.containsKey(pointerId)) return
        val action = if (active.size == 1) TouchMapper.Action.UP else TouchMapper.Action.POINTER_UP
        mapper.onEvent(
            action, pointerId, 1,
            intArrayOf(pointerId), floatArrayOf(x), floatArrayOf(y),
        ).forEach(send)
        active.remove(pointerId)
    }

    fun cancel() {
        active.clear()
        if (enabled) mapper.cancel().forEach(send)
    }
}
