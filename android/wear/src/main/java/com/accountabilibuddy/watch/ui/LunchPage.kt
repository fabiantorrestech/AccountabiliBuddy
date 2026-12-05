package com.accountabilibuddy.watch.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.wear.compose.material3.Button
import androidx.wear.compose.material3.Icon
import androidx.wear.compose.material3.IconButton
import com.accountabilibuddy.watch.R
import androidx.compose.ui.res.painterResource
import androidx.wear.compose.material3.Text
import com.accountabilibuddy.shared.LunchRemote
import com.accountabilibuddy.shared.WatchLunch
import com.accountabilibuddy.shared.WatchText
import com.accountabilibuddy.watch.link.LunchLink
import kotlinx.coroutines.launch
import java.time.Duration
import java.time.Instant
import java.time.LocalTime
import java.time.ZoneId

/**
 * Today's flexible lunch (from the phone): "Start lunch" for the phone's lunch length; while it runs, a ring that
 * empties as it goes with the time left in the middle, −5 / +5 min and "I'm back"; then when it was. The buttons go to
 * the phone, which tells the other devices.
 */
@Composable
fun LunchPage(lunch: WatchLunch, now: State<Instant>, zone: ZoneId) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var unreachable by remember { mutableStateOf(false) }
    fun send(action: String) = scope.launch { unreachable = !LunchLink.send(context, action) }
    fun clock(at: Instant): String = WatchText.clock(LocalTime.ofInstant(at, zone), use24HourClock)

    // Only the running state is read here; the clock is read where the countdown shows, so an idle Lunch page isn't
    // recomposed every second.
    val running by remember(lunch) { derivedStateOf { lunch.isRunning(now.value) } }
    val done by remember(lunch) { derivedStateOf { lunch.isDone(now.value) } }
    // The ✕ asks Count it / Discard it / Keep going (ADR 88); Discard it only when the phone's mode allows it.
    // Keyed on [running]: it closes by itself when lunch ends, so the next lunch never opens on the question.
    var asking by remember(running) { mutableStateOf(false) }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            val ring = 10.dp.toPx()
            val radius = size.minDimension / 2 - 8.dp.toPx() - ring / 2
            ringTrack(radius, ring, Color(0x26FFFFFF))
            if (running) {
                progressArc(lunch.fractionLeft(now.value), radius, ring, Color(LUNCH_COLOR))
            }
        }

        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(4.dp)) {
            when {
                running && asking -> {
                    val at = now.value
                    Text("End lunch?", color = Color(LUNCH_COLOR), fontSize = 14.sp, fontWeight = FontWeight.Medium)
                    Text("${lunch.usedMinutes(at)} of ${lunch.allowanceMinutes ?: lunch.lengthMinutes} min used", color = Color(0xB3FFFFFF), fontSize = 11.sp)
                    // An older phone does not know Count it; its "back" is the same thing.
                    Button(onClick = { asking = false; send(if (lunch.allowanceMinutes == null) LunchRemote.BACK else LunchRemote.COUNT) }) { Text("Count it", fontSize = 13.sp) }
                    // Offered only when the phone's snapshot says the mode allows it.
                    if (lunch.canDiscard(at)) {
                        Button(onClick = { asking = false; send(LunchRemote.DISCARD) }) { Text("Discard it", fontSize = 13.sp) }
                    }
                    Button(onClick = { asking = false }) { Text("Keep going", fontSize = 13.sp) }
                }
                running -> {
                    val end = lunch.end!!
                    val at = now.value
                    Text("Lunch", color = Color(LUNCH_COLOR), fontSize = 13.sp, fontWeight = FontWeight.Medium)
                    Text(WatchText.timer(Duration.between(at, end)), color = Color.White, fontSize = 28.sp, fontWeight = FontWeight.SemiBold)
                    Text("until ${clock(end)}", color = Color(0xB3FFFFFF), fontSize = 11.sp)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        IconButton(onClick = { send(LunchRemote.MINUS) }, enabled = lunch.canShorten(at), modifier = Modifier.size(40.dp)) {
                            Text("−5", fontSize = 14.sp)
                        }
                        IconButton(onClick = { send(LunchRemote.PLUS) }, modifier = Modifier.size(40.dp)) { Text("+5", fontSize = 14.sp) }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        Button(onClick = { send(LunchRemote.BACK) }) { Text("I'm back", fontSize = 13.sp) }
                        IconButton(onClick = { asking = true }, modifier = Modifier.size(48.dp)) { Icon(painterResource(R.drawable.ic_close), contentDescription = "End lunch", modifier = Modifier.size(24.dp)) }
                    }
                }
                done -> {
                    // A discarded lunch is a zero-length piece (ADR 88).
                    val discarded = lunch.start == lunch.end
                    Text(if (discarded) "Lunch discarded" else "Lunch done", color = Color(LUNCH_COLOR), fontSize = 14.sp, fontWeight = FontWeight.Medium)
                    if (!discarded) Text("${clock(lunch.start!!)} – ${clock(lunch.end!!)}", color = Color(0xB3FFFFFF), fontSize = 12.sp)
                    if (lunch.canStartRest(now.value)) {
                        Button(onClick = { send(LunchRemote.REST) }) { Text("Start the rest (${lunch.leftMinutes(now.value)} min left)", fontSize = 12.sp) }
                    }
                }
                else -> {
                    Text("Lunch · ${WatchText.duration(lunch.lengthMinutes)}", color = Color(LUNCH_COLOR), fontSize = 14.sp, fontWeight = FontWeight.Medium)
                    Button(onClick = { send(LunchRemote.START) }) { Text("Start lunch", fontSize = 13.sp) }
                }
            }
            if (unreachable) {
                Text(
                    "Can't reach your phone", color = Color(0xFFFCD34D), fontSize = 10.sp, textAlign = TextAlign.Center,
                    modifier = Modifier.padding(horizontal = 24.dp),
                )
            }
        }
    }
}

/** The day plan's Lunch colour (amber), as on the phone and the PC. */
private const val LUNCH_COLOR = 0xFFCA8A04
