package com.dooscreen.client.protocol

import java.io.EOFException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

object ProtocolCodec {

    fun maxPayloadLength(type: MessageType): Int = when (type) {
        MessageType.VIDEO_FRAME -> ProtocolConstants.MAX_VIDEO_PAYLOAD_BYTES
        MessageType.PING, MessageType.PONG, MessageType.REQUEST_KEYFRAME -> ProtocolConstants.MAX_PING_PAYLOAD_BYTES
        else -> ProtocolConstants.MAX_CONTROL_PAYLOAD_BYTES
    }

    fun encodeFrame(
        type: MessageType,
        flags: Int,
        sessionId: Long,
        sequenceNumber: Long,
        timestampUs: Long,
        payload: ByteArray,
        crypto: DstpSessionCrypto? = null
    ): ByteArray {
        val cap = maxPayloadLength(type)
        if (payload.size > cap) {
            throw ProtocolViolationException("PAYLOAD_TOO_LARGE", "Payload ${payload.size} exceeds $cap for $type")
        }

        val finalFlags = if (crypto != null) flags or ProtocolConstants.FLAG_ENCRYPTED else flags
        val wireLen = if (crypto != null) payload.size + DstpSessionCrypto.OVERHEAD_BYTES else payload.size

        val header = ByteBuffer.allocate(ProtocolConstants.HEADER_SIZE_BYTES)
            .order(ByteOrder.BIG_ENDIAN)
            .put(ProtocolConstants.MAGIC_0)
            .put(ProtocolConstants.MAGIC_1)
            .put(ProtocolConstants.MAGIC_2)
            .put(ProtocolConstants.MAGIC_3)
            .put(ProtocolConstants.VERSION)
            .put(type.code)
            .putShort((finalFlags and 0xFFFF).toShort())
            .putInt((sessionId and 0xFFFFFFFFL).toInt())
            .putInt((sequenceNumber and 0xFFFFFFFFL).toInt())
            .putLong(timestampUs)
            .putInt(wireLen)
            .array()

        val wirePayload = if (crypto != null) crypto.encrypt(header, payload) else payload
        val out = ByteArray(header.size + wirePayload.size)
        System.arraycopy(header, 0, out, 0, header.size)
        System.arraycopy(wirePayload, 0, out, header.size, wirePayload.size)
        return out
    }

    fun encodeUtf8Json(
        type: MessageType,
        sessionId: Long,
        sequenceNumber: Long,
        timestampUs: Long,
        json: String,
        flags: Int = ProtocolConstants.FLAG_NONE,
        crypto: DstpSessionCrypto? = null
    ): ByteArray = encodeFrame(type, flags, sessionId, sequenceNumber, timestampUs, json.toByteArray(Charsets.UTF_8), crypto)

    fun readFrame(input: InputStream, expectedSessionId: Long?, crypto: DstpSessionCrypto? = null): ProtocolFrame? {
        val header = ByteArray(ProtocolConstants.HEADER_SIZE_BYTES)
        val first = input.read(header, 0, header.size)
        if (first == -1) return null
        var offset = first
        while (offset < header.size) {
            val n = input.read(header, offset, header.size - offset)
            if (n == -1) throw EOFException("Unexpected EOF inside DSTP header.")
            offset += n
        }

        if (header[0] != ProtocolConstants.MAGIC_0 ||
            header[1] != ProtocolConstants.MAGIC_1 ||
            header[2] != ProtocolConstants.MAGIC_2 ||
            header[3] != ProtocolConstants.MAGIC_3
        ) {
            throw ProtocolViolationException("BAD_MAGIC", "Invalid DSTP magic header.")
        }

        val version = header[4]
        if (version != ProtocolConstants.VERSION) {
            throw ProtocolViolationException("BAD_VERSION", "Unsupported DSTP version $version.")
        }

        val type = MessageType.fromCode(header[5])
            ?: throw ProtocolViolationException("UNKNOWN_TYPE", "Unknown DSTP message type 0x${header[5].toInt().and(0xFF).toString(16)}.")

        val bb = ByteBuffer.wrap(header).order(ByteOrder.BIG_ENDIAN)
        bb.position(6)
        val flags = bb.short.toInt() and 0xFFFF
        val sessionId = bb.int.toLong() and 0xFFFFFFFFL
        val sequence = bb.int.toLong() and 0xFFFFFFFFL
        val timestampUs = bb.long
        val payloadLen = bb.int.toLong() and 0xFFFFFFFFL

        val cap = maxPayloadLength(type) + if (crypto != null) DstpSessionCrypto.OVERHEAD_BYTES else 0
        if (payloadLen > cap) {
            throw ProtocolViolationException("PAYLOAD_TOO_LARGE", "Frame payload $payloadLen exceeds cap $cap for $type.")
        }

        if (expectedSessionId != null && expectedSessionId != 0L && type != MessageType.HELLO && sessionId != expectedSessionId) {
            throw ProtocolViolationException("STALE_SESSION", "Frame session $sessionId does not match $expectedSessionId.")
        }

        val rawPayload = ByteArray(payloadLen.toInt())
        var pOffset = 0
        while (pOffset < rawPayload.size) {
            val n = input.read(rawPayload, pOffset, rawPayload.size - pOffset)
            if (n == -1) throw EOFException("Unexpected EOF reading DSTP payload.")
            pOffset += n
        }

        val finalPayload = if (crypto != null) {
            if ((flags and ProtocolConstants.FLAG_ENCRYPTED) == 0) {
                throw ProtocolViolationException("UNENCRYPTED_FRAME", "Expected encrypted frame for $type.")
            }
            crypto.decrypt(header, rawPayload)
        } else {
            rawPayload
        }

        return ProtocolFrame(version, type, flags, sessionId, sequence, timestampUs, finalPayload)
    }

    fun decodeVideoFrame(payload: ByteArray): VideoFramePayload {
        if (payload.size < ProtocolConstants.VIDEO_SUB_HEADER_SIZE_BYTES) {
            throw ProtocolViolationException("TRUNCATED_VIDEO", "Video frame payload shorter than sub-header.")
        }
        val bb = ByteBuffer.wrap(payload).order(ByteOrder.BIG_ENDIAN)
        val width = bb.short.toInt() and 0xFFFF
        val height = bb.short.toInt() and 0xFFFF
        val frameFlags = bb.int
        if (width == 0 || width > 8192 || height == 0 || height > 8192) {
            throw ProtocolViolationException("INVALID_DIMENSIONS", "Invalid video frame dimensions ${width}x$height.")
        }
        val annexB = payload.copyOfRange(ProtocolConstants.VIDEO_SUB_HEADER_SIZE_BYTES, payload.size)
        return VideoFramePayload(width, height, frameFlags, annexB)
    }
}
