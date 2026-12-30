package com.dooscreen.client.protocol

object ProtocolConstants {
    const val MAGIC_0: Byte = 'D'.code.toByte()
    const val MAGIC_1: Byte = 'S'.code.toByte()
    const val MAGIC_2: Byte = 'T'.code.toByte()
    const val MAGIC_3: Byte = 'P'.code.toByte()

    const val VERSION: Byte = 2
    const val HEADER_SIZE_BYTES = 28
    const val VIDEO_SUB_HEADER_SIZE_BYTES = 8
    const val DEFAULT_LOOPBACK_PORT = 27183
    const val DEFAULT_USB_TETHER_PORT = 27184

    const val MAX_CONTROL_PAYLOAD_BYTES = 65_536
    const val MAX_VIDEO_PAYLOAD_BYTES = 4_194_304
    const val MAX_PING_PAYLOAD_BYTES = 256

    const val FLAG_NONE = 0
    const val FLAG_KEYFRAME = 0x0001
    const val FLAG_CODEC_CONFIG = 0x0002
    const val FLAG_END_OF_STREAM = 0x0004
    const val FLAG_REQUIRES_ACK = 0x0008
    const val FLAG_ENCRYPTED = 0x0010
}

enum class MessageType(val code: Byte) {
    HELLO(0x01),
    DEVICE_INFO(0x02),
    AUTH_STATUS(0x03),
    CAPABILITIES(0x04),
    START_DISPLAY(0x05),
    STOP_DISPLAY(0x06),
    DISPLAY_CONFIG(0x07),
    VIDEO_CONFIG(0x08),
    VIDEO_FRAME(0x09),
    INPUT_EVENT(0x0A),
    PING(0x0B),
    PONG(0x0C),
    ERROR(0x0D),
    DISCONNECT(0x0E),
    REQUEST_KEYFRAME(0x0F),
    PAIR_PROOF(0x10),
    PAIR_CONFIRM(0x11),
    PAIR_COMMIT(0x12);

    companion object {
        fun fromCode(code: Byte): MessageType? = entries.firstOrNull { it.code == code }
    }
}

class ProtocolViolationException(val code: String, message: String) : Exception(message)

data class ProtocolFrame(
    val version: Byte,
    val type: MessageType,
    val flags: Int,
    val sessionId: Long,
    val sequenceNumber: Long,
    val timestampUs: Long,
    val payload: ByteArray
)

data class VideoFramePayload(
    val width: Int,
    val height: Int,
    val frameFlags: Int,
    val annexBData: ByteArray
)
