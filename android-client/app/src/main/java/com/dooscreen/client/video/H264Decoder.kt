package com.dooscreen.client.video

import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.util.Log
import android.view.Surface
import com.dooscreen.client.protocol.ProtocolConstants
import com.dooscreen.client.transport.QueuedVideoFrame
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

/**
 * Low-latency hardware-first H.264/AVC MediaCodec decoder rendering straight to SurfaceView.
 * Avoids P-frame smearing/glitches by requesting an immediate IDR keyframe from the Host
 * whenever a frame drops or a new Surface is attached, and uses smart setOutputSurface()
 * swaps so rotation/layout changes don't flash black or freeze.
 */
class H264Decoder(
    private val onStatsUpdate: (fps: Double, width: Int, height: Int, decoderName: String) -> Unit,
    private val onRequestKeyframe: () -> Unit = {}
) {
    private val tag = "DooScreenDecoder"
    // 5 compressed frames (~40 KB) absorbs USB micro-bursts without adding noticeable latency.
    private val queue = ArrayBlockingQueue<QueuedVideoFrame>(5)
    private val running = AtomicBoolean(false)
    private val framesRendered = AtomicLong(0)
    private val lastKeyframeReqNs = AtomicLong(0L)
    private var workerThread: Thread? = null
    private var codec: MediaCodec? = null
    @Volatile private var currentSurface: Surface? = null
    @Volatile private var currentWidth = 1280
    @Volatile private var currentHeight = 720
    @Volatile private var targetFps = 60
    @Volatile private var activeDecoderName = "Uninitialized"
    @Volatile private var waitingForKeyframe = true

    fun setTargetFps(fps: Int) {
        val clamped = fps.coerceIn(15, 60)
        targetFps = clamped
        currentSurface?.let { applySurfaceFrameRate(it, clamped) }
    }

    fun attachSurface(surface: Surface, width: Int, height: Int) {
        val prev = currentSurface
        currentSurface = surface
        currentWidth = width.coerceAtLeast(320)
        currentHeight = height.coerceAtLeast(240)
        applySurfaceFrameRate(surface, targetFps)

        if (prev === surface && codec != null) {
            // Same Surface instance (e.g. surfaceChanged fired after layout/insets):
            // keep decoding smoothly with ZERO freeze or keyframe wait!
            startLoopIfNeeded()
            return
        }

        val existing = codec
        if (prev !== surface && existing != null && surface.isValid) {
            try {
                existing.setOutputSurface(surface)
                startLoopIfNeeded()
                requestKeyframeThrottled()
                return
            } catch (ex: Exception) {
                Log.d(tag, "setOutputSurface fallback to recreate: ${ex.message}")
            }
        }

        waitingForKeyframe = true
        requestKeyframeThrottled()
        startLoopIfNeeded()
    }

    fun detachSurface() {
        currentSurface = null
        stop()
    }

    fun enqueue(frame: QueuedVideoFrame) {
        if (!running.get()) return
        val isKey = (frame.flags and ProtocolConstants.FLAG_KEYFRAME) != 0
        val isConfig = (frame.flags and ProtocolConstants.FLAG_CODEC_CONFIG) != 0

        if (isKey || isConfig) {
            // Fresh IDR immediately replaces stale queued P-frames for minimal latency & glitch-free recovery.
            if (isKey || queue.remainingCapacity() == 0) {
                queue.clear()
            }
            queue.offer(frame)
            return
        }

        if (!queue.offer(frame)) {
            // Dropping a P-frame corrupts reference frames for up to 2s unless we wait for a clean IDR!
            queue.clear()
            waitingForKeyframe = true
            requestKeyframeThrottled()
        }
    }

    fun stop() {
        running.set(false)
        workerThread?.interrupt()
        try {
            workerThread?.join(500)
        } catch (_: InterruptedException) {
        }
        workerThread = null
        queue.clear()
        releaseCodec()
    }

    private fun requestKeyframeThrottled() {
        val now = System.nanoTime()
        val prev = lastKeyframeReqNs.get()
        if (prev != 0L && (now - prev) < 400_000_000L) return
        if (lastKeyframeReqNs.compareAndSet(prev, now)) {
            onRequestKeyframe()
        }
    }

    private fun startLoopIfNeeded() {
        if (running.getAndSet(true)) return
        workerThread = Thread(::decodeLoop, "DooScreen-H264Decoder").apply {
            isDaemon = true
            start()
        }
    }

    private fun decodeLoop() {
        val info = MediaCodec.BufferInfo()
        var fpsWindowStartNs = System.nanoTime()
        var lastFrameNs = System.nanoTime()
        var outputDrained = true
        var fpsFrames = 0

        try {
            while (running.get()) {
                val surface = currentSurface
                if (surface == null || !surface.isValid) {
                    Thread.sleep(40)
                    continue
                }

                // 1. Drain any already-decoded frames FIRST so SurfaceView renders immediately with zero extra wait.
                val cPre = codec
                if (cPre != null && !outputDrained) {
                    val result = drainOutput(cPre, info, System.nanoTime() - lastFrameNs)
                    fpsFrames += result.renderedCount
                    if (result.drained) outputDrained = true
                    if (result.error) {
                        releaseCodec()
                        waitingForKeyframe = true
                        outputDrained = true
                        requestKeyframeThrottled()
                    }
                }

                val idleMs = (System.nanoTime() - lastFrameNs) / 1_000_000L
                val pollTimeoutMs = when {
                    outputDrained && idleMs > 500L -> 200L
                    outputDrained && idleMs > 180L -> 35L
                    else -> 2L
                }
                val item = queue.poll(pollTimeoutMs, TimeUnit.MILLISECONDS)
                if (item != null) {
                    lastFrameNs = System.nanoTime()
                    outputDrained = false
                    val isKey = (item.flags and ProtocolConstants.FLAG_KEYFRAME) != 0
                    val isConfig = (item.flags and ProtocolConstants.FLAG_CODEC_CONFIG) != 0

                    if (item.payload.width != currentWidth || item.payload.height != currentHeight || codec == null) {
                        currentWidth = item.payload.width
                        currentHeight = item.payload.height
                        initCodec(surface, currentWidth, currentHeight)
                        waitingForKeyframe = true
                    }

                    if (waitingForKeyframe && !isKey && !isConfig) {
                        requestKeyframeThrottled()
                        continue
                    }
                    if (isKey) waitingForKeyframe = false

                    feedInput(item, info, System.nanoTime() - lastFrameNs)?.let { res ->
                        fpsFrames += res.renderedCount
                        if (res.drained) outputDrained = true
                        if (res.error) {
                            releaseCodec()
                            waitingForKeyframe = true
                            outputDrained = true
                            requestKeyframeThrottled()
                        }
                    }
                }

                val cPost = codec
                if (cPost != null && (item != null || !outputDrained)) {
                    val result = drainOutput(cPost, info, System.nanoTime() - lastFrameNs)
                    fpsFrames += result.renderedCount
                    if (result.drained) outputDrained = true
                    if (result.error) {
                        releaseCodec()
                        waitingForKeyframe = true
                        outputDrained = true
                        requestKeyframeThrottled()
                    }
                }

                val nowNs = System.nanoTime()
                val elapsedSec = (nowNs - fpsWindowStartNs) / 1_000_000_000.0
                if (elapsedSec >= 1.0) {
                    onStatsUpdate(fpsFrames / elapsedSec, currentWidth, currentHeight, activeDecoderName)
                    fpsFrames = 0
                    fpsWindowStartNs = nowNs
                }
            }
        } catch (_: InterruptedException) {
        } finally {
            releaseCodec()
        }
    }

    private data class DrainResult(val renderedCount: Int, val drained: Boolean, val error: Boolean)

    private fun drainOutput(c: MediaCodec, info: MediaCodec.BufferInfo, idleNs: Long): DrainResult {
        var rendered = 0
        var sawAny = false
        return try {
            while (true) {
                val outIdx = c.dequeueOutputBuffer(info, 0)
                if (outIdx >= 0) {
                    sawAny = true
                    val render = info.size > 0
                    c.releaseOutputBuffer(outIdx, render)
                    if (render) {
                        val count = framesRendered.incrementAndGet()
                        rendered++
                        if (count == 1L) {
                            Log.i(tag, "FIRST FRAME RENDERED on SurfaceView (${currentWidth}x$currentHeight)!")
                        }
                    }
                } else if (outIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    sawAny = true
                    Log.i(tag, "Decoder output format changed: ${c.outputFormat}")
                } else {
                    val isDrained = !sawAny && idleNs > 120_000_000L && queue.isEmpty()
                    return DrainResult(rendered, isDrained, false)
                }
            }
            @Suppress("UNREACHABLE_CODE")
            DrainResult(rendered, false, false)
        } catch (ex: Exception) {
            Log.w(tag, "Codec output error, resetting decoder: ${ex.message}")
            DrainResult(rendered, true, true)
        }
    }

    private fun applySurfaceFrameRate(surface: Surface, fps: Int) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && surface.isValid) {
            try {
                surface.setFrameRate(fps.toFloat(), Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
            } catch (_: Throwable) {
            }
        }
    }

    private fun initCodec(surface: Surface, width: Int, height: Int) {
        releaseCodec()
        if (width !in 16..4096 || height !in 16..4096) {
            Log.w(tag, "Refused unsupported video dimensions ${width}x$height.")
            activeDecoderName = "Unavailable (invalid dimensions)"
            return
        }
        try {
            val preferredName = findPreferredAvcDecoderName()
            val c = if (preferredName != null) {
                MediaCodec.createByCodecName(preferredName)
            } else {
                MediaCodec.createDecoderByType("video/avc")
            }

            val format = MediaFormat.createVideoFormat("video/avc", width, height).apply {
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, minOf(2 * 1024 * 1024, maxOf(512 * 1024, width * height)))
                setInteger(MediaFormat.KEY_PRIORITY, 0) // Realtime priority avoids MediaTek DVFS stalls.
                try {
                    setInteger(MediaFormat.KEY_OPERATING_RATE, targetFps)
                } catch (_: Throwable) {
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    try {
                        setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                    } catch (_: Throwable) {
                    }
                }
            }
            c.configure(format, surface, null, 0)
            c.start()
            codec = c
            activeDecoderName = c.name
            Log.i(tag, "Started H.264 decoder '$activeDecoderName' for ${width}x$height @ ${targetFps}fps.")
        } catch (ex: Exception) {
            Log.e(tag, "Failed to initialize MediaCodec H.264 decoder", ex)
            activeDecoderName = "Unavailable (${ex.javaClass.simpleName})"
            codec = null
        }
    }

    private fun feedInput(item: QueuedVideoFrame, info: MediaCodec.BufferInfo, idleNs: Long): DrainResult? {
        val c = codec ?: return null
        var drainResult: DrainResult? = null
        try {
            var inIdx = c.dequeueInputBuffer(4_000)
            if (inIdx < 0) {
                // Drain outputs first to free input buffers on MediaTek/Qualcomm decoders before dropping.
                drainResult = drainOutput(c, info, idleNs)
                if (drainResult.error) return drainResult
                inIdx = c.dequeueInputBuffer(4_000)
            }
            if (inIdx < 0) {
                // Never silently drop a P-frame without recovering from a clean IDR.
                waitingForKeyframe = true
                requestKeyframeThrottled()
                return drainResult
            }
            val buf = c.getInputBuffer(inIdx) ?: return drainResult
            buf.clear()
            val data = item.payload.annexBData
            if (data.size > buf.remaining()) {
                c.queueInputBuffer(inIdx, 0, 0, item.timestampUs, 0)
                waitingForKeyframe = true
                requestKeyframeThrottled()
                return drainResult
            }
            buf.put(data)
            val isKey = (item.flags and ProtocolConstants.FLAG_KEYFRAME) != 0
            val isConfig = (item.flags and ProtocolConstants.FLAG_CODEC_CONFIG) != 0
            // CRITICAL: When Intel QSV combines SPS+PPS+IDR in one Annex-B access unit,
            // label it KEY_FRAME (NOT CODEC_CONFIG alone), otherwise Codec2 skips decoding the IDR!
            val codecFlags = when {
                isKey -> MediaCodec.BUFFER_FLAG_KEY_FRAME
                // Only set CODEC_CONFIG on standalone SPS/PPS buffers (never on P-frames that inline SPS/PPS).
                isConfig && !containsVclSlice(data) -> MediaCodec.BUFFER_FLAG_CODEC_CONFIG
                else -> 0
            }
            c.queueInputBuffer(inIdx, 0, data.size, item.timestampUs, codecFlags)
            return drainResult
        } catch (ex: Exception) {
            Log.w(tag, "Codec input error, recovering: ${ex.message}")
            releaseCodec()
            waitingForKeyframe = true
            requestKeyframeThrottled()
            return drainResult
        }
    }

    private fun containsVclSlice(data: ByteArray): Boolean {
        var i = 0
        while (i + 3 < data.size) {
            val scLen = when {
                data[i] == 0.toByte() && data[i + 1] == 0.toByte() && data[i + 2] == 1.toByte() -> 3
                i + 4 < data.size && data[i] == 0.toByte() && data[i + 1] == 0.toByte() && data[i + 2] == 0.toByte() && data[i + 3] == 1.toByte() -> 4
                else -> 0
            }
            if (scLen > 0) {
                val nalIdx = i + scLen
                if (nalIdx < data.size) {
                    val nalType = data[nalIdx].toInt() and 0x1F
                    if (nalType == 1 || nalType == 5) return true
                }
                i = nalIdx + 1
            } else {
                i++
            }
        }
        return false
    }

    private fun findPreferredAvcDecoderName(): String? {
        return try {
            val infos = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            val avc = infos.filter {
                !it.isEncoder &&
                    !it.name.endsWith(".secure", ignoreCase = true) &&
                    it.supportedTypes.any { t -> t.equals("video/avc", ignoreCase = true) }
            }
            val hw = avc.filter {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) it.isHardwareAccelerated
                else !it.name.startsWith("c2.android.") && !it.name.startsWith("OMX.google.")
            }
            hw.firstOrNull { it.name.contains("low", ignoreCase = true) }?.name
                ?: hw.firstOrNull()?.name
                ?: avc.firstOrNull()?.name
        } catch (_: Throwable) {
            null
        }
    }

    private fun releaseCodec() {
        val c = codec
        codec = null
        if (c != null) {
            try {
                c.stop()
            } catch (_: Throwable) {
            }
            try {
                c.release()
            } catch (_: Throwable) {
            }
        }
    }
}
