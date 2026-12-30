package com.dooscreen.client

import com.dooscreen.client.input.ScaleMode
import com.dooscreen.client.input.TouchInputMapper
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

class TouchInputMapperTest {
    @Test
    fun fitModeIgnoresPillarboxBarsAndMapsCenter() {
        val bar = TouchInputMapper.mapToVideoNormalized(20f, 540f, 2408, 1080, 1280, 720, ScaleMode.FIT)
        assertNull(bar)

        val center = TouchInputMapper.mapToVideoNormalized(1204f, 540f, 2408, 1080, 1280, 720, ScaleMode.FIT)
        assertNotNull(center)
        assertEquals(0.5, center!!.x, 0.01)
        assertEquals(0.5, center.y, 0.01)
    }

    @Test
    fun fillModeMapsCornersWithoutNull() {
        val corner = TouchInputMapper.mapToVideoNormalized(0f, 0f, 2408, 1080, 1280, 720, ScaleMode.FILL)
        assertNotNull(corner)
        assertEquals(0.0, corner!!.x, 0.001)
    }
}
