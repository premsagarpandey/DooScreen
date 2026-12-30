package com.dooscreen.client.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import javax.crypto.AEADBadTagException
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Ephemeral ECDH P-256 + RFC 5869 HKDF-SHA256 + AES-256-GCM session crypto for DSTP/2.
 * Byte-for-byte compatible with Windows DooScreen.Core.Protocol.DstpSessionCrypto.
 * Uses pure Android/Java JCA (hardware-accelerated ARMv8 AES extensions when available).
 */
class DstpSessionCrypto private constructor(
    isHost: Boolean,
    h2cKey: ByteArray,
    c2hKey: ByteArray,
    private val authKey: ByteArray,
    val sasCode: String
) : AutoCloseable {
    companion object {
        const val NONCE_SIZE_BYTES = 12
        const val COUNTER_PREFIX_BYTES = 8
        const val TAG_SIZE_BYTES = 16
        const val OVERHEAD_BYTES = COUNTER_PREFIX_BYTES + TAG_SIZE_BYTES

        fun generateEphemeral(): Triple<KeyPair, String, ByteArray> {
            val kpg = KeyPairGenerator.getInstance("EC")
            kpg.initialize(ECGenParameterSpec("secp256r1"))
            val kp = kpg.generateKeyPair()
            val pubB64 = Base64.getEncoder().encodeToString(kp.public.encoded)
            val nonce = ByteArray(16)
            SecureRandom().nextBytes(nonce)
            return Triple(kp, pubB64, nonce)
        }

        fun derive(
            isHost: Boolean,
            localKeyPair: KeyPair,
            hostPubSpkiB64: String,
            clientPubSpkiB64: String,
            hostNonce16: ByteArray,
            clientNonce16: ByteArray,
            hostDeviceId: String,
            clientDeviceId: String
        ): DstpSessionCrypto {
            if (hostNonce16.size != 16 || clientNonce16.size != 16) {
                throw ProtocolViolationException("BAD_KEY_EXCHANGE", "ECDH nonces must be 16 bytes.")
            }

            val peerPubB64 = if (isHost) clientPubSpkiB64 else hostPubSpkiB64
            val peerSpki = try {
                Base64.getDecoder().decode(peerPubB64)
            } catch (_: IllegalArgumentException) {
                throw ProtocolViolationException("BAD_KEY_EXCHANGE", "Malformed peer public key.")
            }

            val sharedSecret = try {
                val peerPub = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(peerSpki))
                val ka = KeyAgreement.getInstance("ECDH")
                ka.init(localKeyPair.private)
                ka.doPhase(peerPub, true)
                ka.generateSecret()
            } catch (ex: Exception) {
                throw ProtocolViolationException("BAD_KEY_EXCHANGE", "Invalid peer ECDH P-256 key: ${ex.message}")
            }

            val nonceConcat = ByteArray(32)
            System.arraycopy(hostNonce16, 0, nonceConcat, 0, 16)
            System.arraycopy(clientNonce16, 0, nonceConcat, 16, 16)
            val salt = MessageDigest.getInstance("SHA-256").digest(nonceConcat)
            val info = "DOOSCREEN-DSTP2-KEYS|$hostDeviceId|$clientDeviceId".toByteArray(Charsets.UTF_8)

            val okm = hkdfSha256(sharedSecret, salt, info, 96)
            sharedSecret.fill(0)

            val h2cKey = okm.copyOfRange(0, 32)
            val c2hKey = okm.copyOfRange(32, 64)
            val authKey = okm.copyOfRange(64, 96)
            okm.fill(0)

            val sasHash = hmacSha256(authKey, "SAS|$hostPubSpkiB64|$clientPubSpkiB64".toByteArray(Charsets.UTF_8))
            val sasRaw = ByteBuffer.wrap(sasHash, 0, 4).order(ByteOrder.BIG_ENDIAN).int and 0x7FFFFFFF
            val sasCode = "%06d".format(sasRaw % 1_000_000)

            return DstpSessionCrypto(isHost, h2cKey, c2hKey, authKey, sasCode)
        }

        private fun hmacSha256(key: ByteArray, data: ByteArray): ByteArray {
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(key, "HmacSHA256"))
            return mac.doFinal(data)
        }

        private fun hkdfSha256(ikm: ByteArray, salt: ByteArray, info: ByteArray, length: Int): ByteArray {
            val prk = hmacSha256(salt, ikm)
            val okm = ByteArray(length)
            var t = ByteArray(0)
            var offset = 0
            var block = 1
            val mac = Mac.getInstance("HmacSHA256")
            mac.init(SecretKeySpec(prk, "HmacSHA256"))
            while (offset < length) {
                mac.reset()
                if (t.isNotEmpty()) mac.update(t)
                mac.update(info)
                mac.update(block.toByte())
                t = mac.doFinal()
                val copy = minOf(t.size, length - offset)
                System.arraycopy(t, 0, okm, offset, copy)
                offset += copy
                block++
            }
            prk.fill(0)
            return okm
        }

        private fun toHex(bytes: ByteArray): String = bytes.joinToString("") { "%02x".format(it) }

        private fun fromHex(hex: String): ByteArray {
            val out = ByteArray(hex.length / 2)
            for (i in out.indices) {
                out[i] = hex.substring(i * 2, i * 2 + 2).toInt(16).toByte()
            }
            return out
        }

        private fun buildNonce(out: ByteArray, dirByte: Byte, counter: Long) {
            out.fill(0)
            out[0] = dirByte
            ByteBuffer.wrap(out, 4, 8).order(ByteOrder.BIG_ENDIAN).putLong(counter)
        }
    }

    private val txDir: Byte = if (isHost) 0x01 else 0x02
    private val rxDir: Byte = if (isHost) 0x02 else 0x01
    private val txKey = SecretKeySpec(if (isHost) h2cKey else c2hKey, "AES")
    private val rxKey = SecretKeySpec(if (isHost) c2hKey else h2cKey, "AES")
    private val txCipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val rxCipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val txLock = Any()
    private val nonceBufTx = ByteArray(NONCE_SIZE_BYTES)
    private val nonceBufRx = ByteArray(NONCE_SIZE_BYTES)
    private var txCounter = 0L
    private var lastRxCounter = 0L
    @Volatile private var closed = false

    fun computePairingProofHex(pairingKey32: ByteArray, role: String): String {
        val roleBytes = role.toByteArray(Charsets.UTF_8)
        val msg = ByteArray(authKey.size + roleBytes.size)
        System.arraycopy(authKey, 0, msg, 0, authKey.size)
        System.arraycopy(roleBytes, 0, msg, authKey.size, roleBytes.size)
        return toHex(hmacSha256(pairingKey32, msg))
    }

    fun verifyPairingProofHex(pairingKey32: ByteArray, peerRole: String, providedHex: String?): Boolean {
        if (providedHex.isNullOrBlank() || providedHex.length != 64) return false
        return try {
            val expected = fromHex(computePairingProofHex(pairingKey32, peerRole))
            val provided = fromHex(providedHex)
            MessageDigest.isEqual(expected, provided)
        } catch (_: Exception) {
            false
        }
    }

    fun encrypt(headerAad: ByteArray, plaintext: ByteArray): ByteArray {
        synchronized(txLock) {
            if (closed) throw IllegalStateException("Session crypto closed.")
            val counter = ++txCounter
            buildNonce(nonceBufTx, txDir, counter)
            txCipher.init(Cipher.ENCRYPT_MODE, txKey, GCMParameterSpec(128, nonceBufTx))
            txCipher.updateAAD(headerAad)
            val ctAndTag = txCipher.doFinal(plaintext)
            val wire = ByteArray(COUNTER_PREFIX_BYTES + ctAndTag.size)
            ByteBuffer.wrap(wire, 0, COUNTER_PREFIX_BYTES).order(ByteOrder.BIG_ENDIAN).putLong(counter)
            System.arraycopy(ctAndTag, 0, wire, COUNTER_PREFIX_BYTES, ctAndTag.size)
            return wire
        }
    }

    fun decrypt(headerAad: ByteArray, wirePayload: ByteArray): ByteArray {
        if (closed) throw IllegalStateException("Session crypto closed.")
        if (wirePayload.size < OVERHEAD_BYTES) {
            throw ProtocolViolationException("TRUNCATED_ENCRYPTED_FRAME", "Encrypted frame shorter than counter + tag.")
        }
        val counter = ByteBuffer.wrap(wirePayload, 0, COUNTER_PREFIX_BYTES).order(ByteOrder.BIG_ENDIAN).long
        if (counter <= lastRxCounter) {
            throw ProtocolViolationException("REPLAY_DETECTED", "Frame counter $counter is not newer than $lastRxCounter.")
        }
        buildNonce(nonceBufRx, rxDir, counter)
        val plaintext = try {
            rxCipher.init(Cipher.DECRYPT_MODE, rxKey, GCMParameterSpec(128, nonceBufRx))
            rxCipher.updateAAD(headerAad)
            rxCipher.doFinal(wirePayload, COUNTER_PREFIX_BYTES, wirePayload.size - COUNTER_PREFIX_BYTES)
        } catch (_: AEADBadTagException) {
            throw ProtocolViolationException("AUTH_TAG_FAILED", "AES-256-GCM authentication tag verification failed.")
        } catch (ex: Exception) {
            throw ProtocolViolationException("AUTH_TAG_FAILED", "Decrypt failed: ${ex.message}")
        }
        lastRxCounter = counter
        return plaintext
    }

    override fun close() {
        synchronized(txLock) {
            if (closed) return
            closed = true
            authKey.fill(0)
        }
    }
}
