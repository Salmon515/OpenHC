package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.auth.InMemoryTrustStore
import io.github.gcbond.openhc.core.auth.LocalIdentity
import io.github.gcbond.openhc.core.auth.ServiceId
import io.github.gcbond.openhc.core.auth.TrustStore
import io.github.gcbond.openhc.core.auth.TrustStoreCodec
import io.github.gcbond.openhc.core.auth.TrustedPeer
import java.io.IOException

/**
 * 桌面版的信任库：落盘交给 C#（[TrustPersistence]，可用 Windows DPAPI 加密），
 * 内容格式仍用 core:auth 的版本化编码。
 *
 * 首次配对成功时整份重写；写不进去就不更新内存，异常抛给认证层，本次配对按失败处理。
 */
class DesktopTrustStore(private val persistence: TrustPersistence) : TrustStore {

    private var memory: InMemoryTrustStore = loadInitial()

    private fun loadInitial(): InMemoryTrustStore {
        val bytes = persistence.load() ?: return InMemoryTrustStore()
        return try {
            InMemoryTrustStore(TrustStoreCodec.decode(bytes))
        } catch (e: Exception) {
            throw IOException("信任库无法解析：${e.message}", e)
        }
    }

    @Synchronized
    override fun findLocalIdentity(serviceId: ServiceId, authId: ByteArray): LocalIdentity? =
        memory.findLocalIdentity(serviceId, authId)

    @Synchronized
    override fun findPeer(serviceId: ServiceId, authId: ByteArray): TrustedPeer? =
        memory.findPeer(serviceId, authId)

    @Synchronized
    override fun commitPairing(identity: LocalIdentity, peer: TrustedPeer) {
        val next = InMemoryTrustStore(memory.snapshot())
        next.commitPairing(identity, peer)
        val encoded = TrustStoreCodec.encode(next.snapshot())
        if (!persistence.save(encoded)) throw IOException("信任库写入失败")
        memory = next
    }

    /** 已配对的手机数（界面显示用）。 */
    @Synchronized
    fun peerCount(): Int = memory.snapshot().peers.size

    /** 清空所有配对记录。会话进行中不要调用。 */
    @Synchronized
    fun clear(): Boolean {
        memory = InMemoryTrustStore()
        return persistence.clear()
    }
}
