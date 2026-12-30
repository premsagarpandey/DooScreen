package com.dooscreen.client.util

import android.content.Context
import android.hardware.display.DisplayManager
import android.media.MediaCodecList
import android.os.Build
import android.view.Display
import android.view.WindowManager

data class DeviceHardwareCapabilities(
    val deviceName: String,
    val manufacturer: String,
    val model: String,
    val osVersion: String,
    val architecture: String,
    val screenWidth: Int,
    val screenHeight: Int,
    val refreshRateHz: Double,
    val densityDpi: Int,
    val hardwareAvcDecoders: List<String>
)

object DeviceCapabilities {
    fun detect(context: Context): DeviceHardwareCapabilities {
        val dm = context.resources.displayMetrics
        val wm = context.getSystemService(Context.WINDOW_SERVICE) as WindowManager

        val displayManager = context.getSystemService(Context.DISPLAY_SERVICE) as? DisplayManager
        val defaultDisplay = displayManager?.getDisplay(Display.DEFAULT_DISPLAY)
        val refreshRate = try {
            (defaultDisplay?.refreshRate ?: 60f).toDouble()
        } catch (_: Throwable) {
            60.0
        }

        val (realW, realH) = try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val bounds = wm.maximumWindowMetrics.bounds
                Pair(bounds.width(), bounds.height())
            } else {
                Pair(dm.widthPixels, dm.heightPixels)
            }
        } catch (_: Throwable) {
            val mode = defaultDisplay?.mode
            if (mode != null) Pair(mode.physicalWidth, mode.physicalHeight) else Pair(dm.widthPixels, dm.heightPixels)
        }
        val refresh = refreshRate

        val landW = maxOf(realW, realH)
        val landH = minOf(realW, realH)

        val hwDecoders = findHardwareAvcDecoders()
        val arch = Build.SUPPORTED_ABIS.firstOrNull() ?: "unknown"
        val friendly = "${Build.MANUFACTURER} ${Build.MODEL}".trim()

        return DeviceHardwareCapabilities(
            deviceName = friendly,
            manufacturer = Build.MANUFACTURER,
            model = Build.MODEL,
            osVersion = Build.VERSION.RELEASE ?: Build.VERSION.SDK_INT.toString(),
            architecture = arch,
            screenWidth = landW,
            screenHeight = landH,
            refreshRateHz = refresh,
            densityDpi = dm.densityDpi,
            hardwareAvcDecoders = hwDecoders
        )
    }

    private fun findHardwareAvcDecoders(): List<String> {
        return try {
            MediaCodecList(MediaCodecList.REGULAR_CODECS)
                .codecInfos
                .filter { info ->
                    !info.isEncoder && info.supportedTypes.any { it.equals("video/avc", ignoreCase = true) }
                }
                .filter { info ->
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                        info.isHardwareAccelerated
                    } else {
                        val n = info.name.lowercase()
                        !n.startsWith("omx.google.") && !n.startsWith("c2.android.")
                    }
                }
                .map { it.name }
        } catch (_: Throwable) {
            emptyList()
        }
    }
}
