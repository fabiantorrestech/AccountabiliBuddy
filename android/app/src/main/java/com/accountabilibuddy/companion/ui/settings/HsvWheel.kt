package com.accountabilibuddy.companion.ui.settings

import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import java.util.Locale
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.sin

private val DISC_SIZE = 150.dp
private val BAR_WIDTH = 28.dp
private val BAR_TOUCH_WIDTH = 48.dp

/**
 * Hue/saturation disc (angle = hue, radius = saturation) with a vertical brightness bar beside it. Mirrors the PC's colour wheel.
 * [hex] is the committed opaque colour (#RRGGBB). While a finger is down, [onLive] gets each colour (preview only); [onCommit] fires once
 * when the finger lifts (or a TalkBack action runs), so nothing is written per frame. H/S/V are kept here so a grey keeps its hue.
 */
@Composable
fun HsvWheel(hex: String, onLive: (String) -> Unit, onCommit: (String) -> Unit, modifier: Modifier = Modifier) {
    val values = remember { parseHsv(hex) ?: floatArrayOf(0f, 0f, 1f) }
    // Bumped on every change so the canvases and semantics (which read the array, not state) redraw.
    val tick = remember { mutableFloatStateOf(0f) }
    val liveCb by rememberUpdatedState(onLive)
    val commitCb by rememberUpdatedState(onCommit)

    // An outside change (swatch, typed hex) moves the markers; our own commit comes back equal and is ignored.
    LaunchedEffect(hex) {
        val parsed = parseHsv(hex)
        if (parsed != null && !hex.equals(toHex(values), ignoreCase = true)) { parsed.copyInto(values); tick.floatValue += 1f }
    }
    fun live() { liveCb(toHex(values)); tick.floatValue += 1f }
    fun commit() { commitCb(toHex(values)); tick.floatValue += 1f }
    fun nudge(index: Int, by: Float) {
        values[index] = if (index == 0) (values[0] + by + 360f) % 360f else (values[index] + by).coerceIn(0f, 1f)
        commit()
    }

    Row(
        modifier.semantics {
            tick.floatValue
            contentDescription = "Colour wheel"
            stateDescription = toHex(values)
            customActions = listOf(
                CustomAccessibilityAction("Hue forward") { nudge(0, 15f); true },
                CustomAccessibilityAction("Hue back") { nudge(0, -15f); true },
                CustomAccessibilityAction("More vivid") { nudge(1, 0.1f); true },
                CustomAccessibilityAction("Less vivid") { nudge(1, -0.1f); true },
                CustomAccessibilityAction("Lighter") { nudge(2, 0.1f); true },
                CustomAccessibilityAction("Darker") { nudge(2, -0.1f); true },
            )
        },
        horizontalArrangement = Arrangement.spacedBy(16.dp, Alignment.CenterHorizontally), verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(DISC_SIZE)
                .pointerInput(Unit) {
                    detectTapGestures { p -> setFromDisc(values, p, size.width / 2f); live(); commit() }
                }
                .pointerInput(Unit) {
                    detectDragGestures(
                        onDragStart = { p -> setFromDisc(values, p, size.width / 2f); live() },
                        onDragEnd = { commit() }, onDragCancel = { commit() },
                    ) { change, _ -> change.consume(); setFromDisc(values, change.position, size.width / 2f); live() }
                }
                .drawWithCache {
                    // The two gradients depend only on the disc's size; the white one fades to transparent WHITE (not black) so mid-radius colours stay clean.
                    val r = size.minDimension / 2f
                    val hues = Brush.sweepGradient(HUE_STOPS.map { Color(android.graphics.Color.HSVToColor(floatArrayOf(it, 1f, 1f))) })
                    val fade = Brush.radialGradient(listOf(Color.White, Color.White.copy(alpha = 0f)), radius = r)
                    onDrawBehind {
                        tick.floatValue
                        drawCircle(hues, radius = r)
                        drawCircle(fade, radius = r)
                        drawCircle(Color.Black.copy(alpha = 1f - values[2]), radius = r)
                        val a = Math.toRadians(values[0].toDouble())
                        marker(Offset(center.x + (cos(a) * values[1] * r).toFloat(), center.y + (sin(a) * values[1] * r).toFloat()))
                    }
                },
        ) {}
        // The touch target is 48 dp wide; the bar itself (28 dp) is drawn centred inside it.
        Box(
            Modifier.width(BAR_TOUCH_WIDTH).height(DISC_SIZE)
                .pointerInput(Unit) { detectTapGestures { p -> values[2] = brightnessAt(p.y, size.height.toFloat()); live(); commit() } }
                .pointerInput(Unit) {
                    detectDragGestures(onDragStart = { p -> values[2] = brightnessAt(p.y, size.height.toFloat()); live() }, onDragEnd = { commit() }, onDragCancel = { commit() }) { change, _ ->
                        change.consume(); values[2] = brightnessAt(change.position.y, size.height.toFloat()); live()
                    }
                }
                .drawWithCache {
                    val barWidth = BAR_WIDTH.toPx()
                    val left = (size.width - barWidth) / 2f
                    val corner = androidx.compose.ui.geometry.CornerRadius(8.dp.toPx())
                    onDrawBehind {
                        tick.floatValue
                        val top = Color(android.graphics.Color.HSVToColor(floatArrayOf(values[0], values[1], 1f)))
                        drawRoundRect(
                            Brush.verticalGradient(listOf(top, Color.Black)), topLeft = Offset(left, 0f),
                            size = Size(barWidth, size.height), cornerRadius = corner,
                        )
                        marker(Offset(size.width / 2f, (1f - values[2]) * size.height))
                    }
                },
        )
    }
}

// Hue stops every 60 degrees, closing the loop on red.
private val HUE_STOPS = listOf(0f, 60f, 120f, 180f, 240f, 300f, 360f)

private fun brightnessAt(y: Float, height: Float): Float = (1f - y / height).coerceIn(0f, 1f)

private fun setFromDisc(values: FloatArray, p: Offset, radius: Float) {
    val dx = p.x - radius
    val dy = p.y - radius
    var deg = Math.toDegrees(atan2(dy, dx).toDouble()).toFloat()
    if (deg < 0f) deg += 360f
    values[0] = deg
    values[1] = (hypot(dx, dy) / radius).coerceIn(0f, 1f)
}

private fun toHex(values: FloatArray): String = String.format(Locale.ROOT, "#%06X", android.graphics.Color.HSVToColor(values) and 0xFFFFFF)

private fun parseHsv(hex: String): FloatArray? = runCatching {
    FloatArray(3).also { android.graphics.Color.colorToHSV(android.graphics.Color.parseColor(hex), it) }
}.getOrNull()

// White ring with a dark edge, readable on any colour.
private fun DrawScope.marker(at: Offset) {
    drawCircle(Color.Black.copy(alpha = 0.7f), radius = 9.dp.toPx(), center = at, style = Stroke(width = 4.dp.toPx()))
    drawCircle(Color.White, radius = 8.dp.toPx(), center = at, style = Stroke(width = 2.dp.toPx()))
}
