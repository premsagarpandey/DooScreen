package com.dooscreen.client

import com.dooscreen.client.protocol.DstpSessionCrypto
import com.dooscreen.client.protocol.MessageType
import com.dooscreen.client.protocol.ProtocolCodec
import com.dooscreen.client.protocol.ProtocolConstants
import com.dooscreen.client.protocol.ProtocolViolationException
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayInputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.SecureRandom

class ProtocolCodecTest {
    @Test
    fun roundTripJsonAndVideoFrame() {
        val hello = ProtocolCodec.encodeUtf8Json(MessageType.HELLO, 42L, 1L, 100L, """{"protocolVersion":2}""")
        val sub = ByteBuffer.allocate(8 + 6).order(ByteOrder.BIG_ENDIAN)
            .putShort(1280)
            .putShort(720)
            .putInt(ProtocolConstants.FLAG_KEYFRAME)
            .put(byteArrayOf(0, 0, 0, 1, 0x65, 0x88.toByte()))
            .array()
        val video = ProtocolCodec.encodeFrame(MessageType.VIDEO_FRAME, ProtocolConstants.FLAG_KEYFRAME, 42L, 2L, 200L, sub)

        val stream = ByteArrayInputStream(hello + video)
        val f1 = ProtocolCodec.readFrame(stream, null)
        assertNotNull(f1)
        assertEquals(MessageType.HELLO, f1!!.type)
        assertEquals(42L, f1.sessionId)

        val f2 = ProtocolCodec.readFrame(stream, 42L)
        assertNotNull(f2)
        val decoded = ProtocolCodec.decodeVideoFrame(f2!!.payload)
        assertEquals(1280, decoded.width)
        assertEquals(720, decoded.height)
        assertArrayEquals(byteArrayOf(0, 0, 0, 1, 0x65, 0x88.toByte()), decoded.annexBData)
    }

    @Test
    fun ecdhHkdfAesGcm_MatchesSas_BlocksReplayAndTamper() {
        val (hostKp, hostPub, hostNonce) = DstpSessionCrypto.generateEphemeral()
        val (cliKp, cliPub, cliNonce) = DstpSessionCrypto.generateEphemeral()
        val hostCrypto = DstpSessionCrypto.derive(true, hostKp, hostPub, cliPub, hostNonce, cliNonce, "host-1", "cli-1")
        val cliCrypto = DstpSessionCrypto.derive(false, cliKp, hostPub, cliPub, hostNonce, cliNonce, "host-1", "cli-1")

        assertEquals(hostCrypto.sasCode, cliCrypto.sasCode)
        assertEquals(6, hostCrypto.sasCode.length)

        val psk = ByteArray(32).also { SecureRandom().nextBytes(it) }
        assertTrue(hostCrypto.verifyPairingProofHex(psk, "android", cliCrypto.computePairingProofHex(psk, "android")))
        assertFalse(hostCrypto.verifyPairingProofHex(psk, "android", hostCrypto.computePairingProofHex(psk, "host")))

        val enc = ProtocolCodec.encodeUtf8Json(MessageType.PING, 77L, 1L, 999L, """{"echoTimestampUs":12345}""", crypto = hostCrypto)
        val frame = ProtocolCodec.readFrame(ByteArrayInputStream(enc), 77L, cliCrypto)
        assertNotNull(frame)
        assertEquals("""{"echoTimestampUs":12345}""", frame!!.payload.toString(Charsets.UTF_8))

        // Replay must fail.
        try {
            ProtocolCodec.readFrame(ByteArrayInputStream(enc), 77L, cliCrypto)
            fail("Expected replay rejection")
        } catch (ex: ProtocolViolationException) {
            assertEquals("REPLAY_DETECTED", ex.code)
        }

        // Tampered header AAD must fail.
        val enc2 = ProtocolCodec.encodeUtf8Json(MessageType.PING, 77L, 2L, 999L, "{}", crypto = hostCrypto)
        enc2[15] = (enc2[15].toInt() xor 0xFF).toByte()
        try {
            ProtocolCodec.readFrame(ByteArrayInputStream(enc2), 77L, cliCrypto)
            fail("Expected tag mismatch rejection")
        } catch (ex: ProtocolViolationException) {
            assertEquals("AUTH_TAG_FAILED", ex.code)
        }

        // Plaintext downgrade must fail.
        val plain = ProtocolCodec.encodeUtf8Json(MessageType.PING, 77L, 3L, 999L, "{}")
        try {
            ProtocolCodec.readFrame(ByteArrayInputStream(plain), 77L, cliCrypto)
            fail("Expected unencrypted downgrade rejection")
        } catch (ex: ProtocolViolationException) {
            assertEquals("UNENCRYPTED_FRAME", ex.code)
        }
    }

    @Test(expected = ProtocolViolationException::class)
    fun rejectsBadMagic() {
        val bad = ByteArray(ProtocolConstants.HEADER_SIZE_BYTES)
        bad[0] = 'X'.code.toByte()
        ProtocolCodec.readFrame(ByteArrayInputStream(bad), null)
    }

    @Test(expected = ProtocolViolationException::class)
    fun rejectsStaleSession() {
        val pkt = ProtocolCodec.encodeUtf8Json(MessageType.STOP_DISPLAY, 999L, 1L, 0L, "{}")
        ProtocolCodec.readFrame(ByteArrayInputStream(pkt), 123L)
    }
}
