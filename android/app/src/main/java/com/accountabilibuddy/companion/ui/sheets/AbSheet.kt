package com.accountabilibuddy.companion.ui.sheets

import android.content.res.Configuration
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.ArrowBack
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.activity.compose.BackHandler
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.accountabilibuddy.companion.ui.NoWindowAnimationWhenOff
import com.accountabilibuddy.companion.ui.abVerticalScroll
import kotlinx.coroutines.launch
import com.accountabilibuddy.companion.ui.theme.Ab

/** The least a typed-in sheet keeps above the keyboard when the window has that room (AB-Bugs #28). */
private val TYPED_SHEET_MIN = 260.dp

/** A typed-in sheet shorter than this (header, footer and a field don't all fit) scrolls its header and footer with the content. */
private val TYPED_SHEET_COMPACT = 200.dp

/** Windows shorter than this (dp) may rise for the keyboard even in portrait (a split screen). */
private const val SHORT_WINDOW_DP = 480

/** The keyboard height (dp) over which a short sheet's rise eases in. */
private const val RISE_EASE_DP = 100

/**
 * The round 2 phone sheet (brief §3.7; R7 reuses it): one of two fixed heights ([AbSheetHeight]), a drag handle, the [title] with a
 * muted [subtitle], an optional accent back arrow ([onBack], for a nested page), an optional [titleAction] at the end of the title
 * line ("Goals ›"), an optional [icon] (the section's own, beside the title), the content, and a sticky [footer] for a primary action or a note. The header and the footer stay put; content
 * longer than the sheet scrolls between them. The scrim is the theme's scrim at 60%. It always opens at its full height (no
 * half-open step).
 *
 * Rows are [AbSheetRow]s (58 dp or more). The older free-height sheet is [com.accountabilibuddy.companion.ui.kit.AbSheet]; this one is
 * for the round 2 menus and pickers.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AbSheet(
    title: String,
    onDismiss: () -> Unit,
    height: AbSheetHeight = AbSheetHeight.Half,
    subtitle: String? = null,
    onBack: (() -> Unit)? = null,
    titleAction: (@Composable () -> Unit)? = null,
    icon: ImageVector? = null,
    footer: (@Composable ColumnScope.() -> Unit)? = null,
    aboveKeyboard: Boolean = false,
    /** FX-A: this sheet's own guard (a sheet that holds a draft of its own); the flow's [LocalSheetDiscardGuard] otherwise. */
    discardGuard: SheetDiscardGuard? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    val colors = Ab.colors
    val shapes = Ab.shapes
    val sheetHeight = (LocalConfiguration.current.screenHeightDp * height.fraction).dp
    // FX-A: inside a flow that holds unsaved changes, a swipe down, a tap outside and Back ask first and the sheet stays (or comes back).
    val guard by rememberUpdatedState(discardGuard ?: LocalSheetDiscardGuard.current)
    val scope = rememberCoroutineScope()
    val sheetState = rememberModalBottomSheetState(
        skipPartiallyExpanded = true,
        confirmValueChange = { target ->
            val held = guard
            if (target == SheetValue.Hidden && held != null && SheetDiscardRules.refuses(true, held.dirty)) {
                held.ask()
                false
            } else {
                true
            }
        },
    )
    val refusing = guard?.let { SheetDiscardRules.refuses(true, it.dirty) } == true
    ModalBottomSheet(
        // While there is something to lose Back is taken over (the BackHandler below asks), so a predictive back never starts the sheet's
        // own hide and can't leave it shrunk when the question is answered "Keep editing" (review S1).
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = !refusing),
        onDismissRequest = {
            val held = guard
            if (held != null && SheetDiscardRules.refuses(true, held.dirty)) {
                // Safety net: if the sheet was hidden anyway, bring it back, then ask.
                held.ask()
                scope.launch { runCatching { sheetState.show() } }
            } else {
                onDismiss()
            }
        },
        sheetState = sheetState,
        // A sheet that is typed in handles the keyboard itself (below, against Material's own keyboard padding), so it never grows or moves.
        contentWindowInsets = if (aboveKeyboard) ({ WindowInsets(0, 0, 0, 0) }) else ({ BottomSheetDefaults.windowInsets }),
        shape = RoundedCornerShape(topStart = shapes.large, topEnd = shapes.large),
        containerColor = colors.surface,
        contentColor = colors.ink,
        scrimColor = MaterialTheme.colorScheme.scrim.copy(alpha = 0.6f),
        dragHandle = {
            Box(Modifier.padding(top = 10.dp, bottom = 6.dp).size(width = 36.dp, height = 4.dp).background(colors.faint, shapes.pill))
        },
    ) {
        NoWindowAnimationWhenOff()
        BackHandler(enabled = refusing) { guard?.ask?.invoke() }
        // A sheet that is typed in ([aboveKeyboard]) keeps its top edge where it is while the keyboard comes and goes: the keyboard covers
        // its lower part, and its content and footer fit in what is left above it. Material3's ModalBottomSheet pads its whole area by the
        // keyboard (Box(fillMaxSize().imePadding()), whatever contentWindowInsets says), which on its own lifts and squeezes the sheet to
        // the top of the screen (owner, 2026-11-23); so the sheet takes the keyboard's height off its own, read at layout time so the
        // keyboard's slide doesn't recompose the sheet on every frame. Nav-bar padding nests inside that padding, so it isn't counted twice.
        val keyboard = WindowInsets.ime
        val statusBar = WindowInsets.statusBars
        // AB-Bugs #28: with little room above the keyboard (a phone in landscape, a split screen) the fixed header and footer took all
        // of it and the keyboard hid the field. Then the sheet rises as far as it can ([TYPED_SHEET_MIN]) and, still short of room
        // ([compact], [TYPED_SHEET_COMPACT]), the header and the footer scroll with the content, which opens scrolled to just below the
        // title, so the field shows at the top. Every height is kept between 0 and what the sheet is given, so no window size or
        // keyboard can make the measuring throw.
        var compact by remember { mutableStateOf(false) }
        val scroll = rememberScrollState()
        var headerPx by remember { mutableIntStateOf(0) }
        // Going compact moves the header into the scrolled content; it is scrolled out of sight by its own height, and leaving compact
        // scrolls back by what was applied, so the content keeps its place both ways. While a field in the content has focus nothing is
        // scrolled: the content then keeps its screen position (the header only adds room above), so a focused field is never pushed away.
        var applied by remember { mutableIntStateOf(0) }
        var contentFocused by remember { mutableStateOf(false) }
        LaunchedEffect(compact, headerPx) {
            val target = if (compact && !contentFocused) headerPx else 0
            if (target != applied) {
                scroll.scrollBy((target - applied).toFloat())
                applied = target
            }
        }
        // Rising for the keyboard (below) is for a window with little height; in portrait the sheet's top edge stays put (owner, 2026-11-23).
        val config = LocalConfiguration.current
        val mayRise = config.orientation == Configuration.ORIENTATION_LANDSCAPE || config.screenHeightDp < SHORT_WINDOW_DP
        val sheetSize = if (aboveKeyboard) {
            Modifier.layout { measurable, constraints ->
                val ime = keyboard.getBottom(this)
                val least = TYPED_SHEET_MIN.roundToPx()
                val full = sheetHeight.roundToPx()
                // It rises no higher than the status bar's lower edge (the sheet's room reaches the top of the screen).
                val room = constraints.maxHeight - statusBar.getTop(this)
                val wanted = if (ime > 0) {
                    if (mayRise) {
                        // The floor eases in over the keyboard's first 100 dp, so a sheet shorter than it doesn't jump when the keyboard starts.
                        val floor = maxOf(minOf(least, room), full)
                        val t = (ime / RISE_EASE_DP.dp.toPx()).coerceIn(0f, 1f)
                        maxOf(full - ime, (full + (floor - full) * t).toInt())
                    } else {
                        full - ime
                    }
                } else {
                    full
                }
                val height = wanted.coerceAtMost(constraints.maxHeight).coerceAtLeast(0)
                val short = height < TYPED_SHEET_COMPACT.roundToPx()
                if (compact != short) compact = short
                val placeable = measurable.measure(constraints.copy(minHeight = height, maxHeight = height))
                layout(placeable.width, placeable.height) { placeable.place(0, 0) }
            }
        } else {
            Modifier.height(sheetHeight)
        }
        val header: @Composable () -> Unit = {
            Row(
                Modifier.fillMaxWidth().padding(start = if (onBack != null) 4.dp else 24.dp, end = 12.dp, top = 4.dp, bottom = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (onBack != null) {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Outlined.ArrowBack, contentDescription = "Back", tint = colors.accent, modifier = Modifier.size(22.dp))
                    }
                }
                if (icon != null) {
                    Icon(icon, contentDescription = null, tint = colors.muted, modifier = Modifier.padding(end = 10.dp).size(24.dp))
                }
                Column(Modifier.weight(1f)) {
                    Text(
                        title, style = Ab.type.body.copy(fontSize = 17.sp), fontWeight = FontWeight.SemiBold, color = colors.ink,
                        maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.semantics { heading() },
                    )
                    if (subtitle != null) {
                        Text(subtitle, style = Ab.type.small.copy(fontSize = 13.5.sp), color = colors.muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
                titleAction?.invoke()
            }
        }
        val foot: @Composable () -> Unit = {
            if (footer != null) {
                HorizontalDivider(color = colors.line, thickness = 1.dp)
                Column(Modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = footer)
            }
        }
        // The content keeps its place in the tree whichever way the header and footer sit, so a focused field keeps its focus.
        Column(Modifier.fillMaxWidth().then(sheetSize).navigationBarsPadding()) {
            if (!compact) header()
            Column(
                Modifier.weight(1f).fillMaxWidth().onFocusChanged { contentFocused = it.hasFocus }.abVerticalScroll(scroll).padding(bottom = 8.dp),
                verticalArrangement = Arrangement.Top,
            ) {
                if (compact) Box(Modifier.onSizeChanged { headerPx = it.height }) { header() }
                content()
                if (compact) foot()
            }
            if (!compact) foot()
        }
    }
}
