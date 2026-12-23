package io.github.gcbond.openhc.desktop.bridge

import io.github.gcbond.openhc.core.auth.crypto.AesGcm
import io.github.gcbond.openhc.core.auth.crypto.Ed25519Keys
import io.github.gcbond.openhc.core.auth.crypto.HmacSha256
import io.github.gcbond.openhc.core.auth.crypto.Modp
import io.github.gcbond.openhc.core.auth.crypto.Sha256
import io.github.gcbond.openhc.core.auth.crypto.X25519Keys

/**
 * 开发自检：把认证要用的密码原语在 IKVM 的 .NET 运行时里跑一遍。
 * 不是生产逻辑；只用来在没手机时确认 JCE / BouncyCastle / BigInteger 没有在转译后坏掉。
 */
fun cryptoCheck(): String {
    val key = ByteArray(16) { (it + 1).toByte() }
    val nonce = ByteArray(12) { (0xA0 + it).toByte() }
    val aad = "openhc-aad".toByteArray()
    val plain = "openhc-selftest".toByteArray()

    val sealed = AesGcm.encrypt(key, nonce, aad, plain)
    val opened = AesGcm.decrypt(key, nonce, aad, sealed) ?: error("AES-GCM 解密失败")
    require(opened.contentEquals(plain)) { "AES-GCM 往返不一致" }

    require(HmacSha256.mac(key, plain).size == HmacSha256.LENGTH) { "HMAC 长度不对" }
    require(Sha256.digest(plain).size == 32) { "SHA-256 长度不对" }

    val started = System.nanoTime()
    val modexp = Modp.modPow(byteArrayOf(2), byteArrayOf(3), Modp.LENGTH_3072)
    val modexpMs = (System.nanoTime() - started) / 1_000_000
    require(modexp.size == Modp.LENGTH_3072) { "3072 位模幂长度不对" }

    val seed = ByteArray(32).also { it[0] = 1 }
    val publicKey = Ed25519Keys.publicKey(seed)
    val signature = Ed25519Keys.sign(seed, plain)
    require(Ed25519Keys.verify(publicKey, plain, signature)) { "Ed25519 验签失败" }

    val a = ByteArray(32).also { it[0] = 7 }
    val b = ByteArray(32).also { it[0] = 9 }
    val sharedA = X25519Keys.agree(a, X25519Keys.publicKey(b)) ?: error("X25519 协商失败")
    val sharedB = X25519Keys.agree(b, X25519Keys.publicKey(a)) ?: error("X25519 协商失败")
    require(sharedA.contentEquals(sharedB)) { "X25519 双方共享秘密不一致" }

    return "AES-GCM / HMAC / SHA-256 / Ed25519 / X25519 正常；3072 位模幂 ${modexpMs}ms"
}
