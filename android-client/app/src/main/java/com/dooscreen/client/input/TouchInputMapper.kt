package com.dooscreen.client.input

enum class ScaleMode {
    FIT,
    FILL
}

data class NormalizedPoint(val x: Double, val y: Double)

object TouchInputMapper {
    /**
     * Maps view touch pixel coordinates (touchX, touchY) into normalized virtual display coordinates [0..1],
     * respecting Fit (ignores pillarbox/letterbox bars) or Fill (accounts for center crop).
     */
    fun mapToVideoNormalized(
        touchX: Float,
        touchY: Float,
        viewWidth: Int,
        viewHeight: Int,
        videoWidth: Int,
        videoHeight: Int,
        scaleMode: ScaleMode
    ): NormalizedPoint? {
        if (viewWidth <= 0 || viewHeight <= 0 || videoWidth <= 0 || videoHeight <= 0) return null

        val nx = (touchX / viewWidth.toFloat()).toDouble().coerceIn(0.0, 1.0)
        val ny = (touchY / viewHeight.toFloat()).toDouble().coerceIn(0.0, 1.0)

        val viewAspect = viewWidth.toDouble() / viewHeight.toDouble()
        val videoAspect = videoWidth.toDouble() / videoHeight.toDouble()

        var u = nx
        var v = ny

        if (scaleMode == ScaleMode.FIT) {
            if (viewAspect > videoAspect) {
                val contentRatio = videoAspect / viewAspect
                val bar = (1.0 - contentRatio) * 0.5
                if (nx < bar || nx > 1.0 - bar) return null
                u = (nx - bar) / contentRatio
            } else if (viewAspect < videoAspect) {
                val contentRatio = viewAspect / videoAspect
                val bar = (1.0 - contentRatio) * 0.5
                if (ny < bar || ny > 1.0 - bar) return null
                v = (ny - bar) / contentRatio
            }
        } else {
            if (viewAspect > videoAspect) {
                val visibleV = videoAspect / viewAspect
                val offset = (1.0 - visibleV) * 0.5
                v = offset + ny * visibleV
            } else if (viewAspect < videoAspect) {
                val visibleU = viewAspect / videoAspect
                val offset = (1.0 - visibleU) * 0.5
                u = offset + nx * visibleU
            }
        }

        return NormalizedPoint(u.coerceIn(0.0, 1.0), v.coerceIn(0.0, 1.0))
    }
}
