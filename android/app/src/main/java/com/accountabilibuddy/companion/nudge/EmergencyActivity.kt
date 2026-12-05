package com.accountabilibuddy.companion.nudge

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.Alignment
import com.accountabilibuddy.companion.ui.setAbContent
import com.accountabilibuddy.companion.ui.shell.GuardFrame
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import com.accountabilibuddy.companion.CompanionApp
import com.accountabilibuddy.companion.ui.CompanionTheme

/** "Need my phone" from the parked notice during a session on another device: the emergency chooser on its own. */
class EmergencyActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val app = application as CompanionApp
        setAbContent {
            CompanionTheme {
                GuardFrame(Modifier.fillMaxSize().background(Color(0xFF0B1F1E)).padding(28.dp), contentAlignment = Alignment.Center) {
                    EmergencyChooser(app.emergency, onStarted = {
                        app.refreshSoon()
                        // ADR 73: emergency phone time leaves the phone free (no screen; the session's lock lifts).
                        com.accountabilibuddy.companion.essentials.SessionLock.reconcile(this@EmergencyActivity)
                        finish()
                    }, onBack = { finish() })
                }
            }
        }
    }

    // The Essentials return watch never covers this chooser while it shows.
    override fun onStart() {
        super.onStart()
        (application as CompanionApp).chooserScreensStarted++
    }

    override fun onStop() {
        val app = application as CompanionApp
        app.chooserScreensStarted = (app.chooserScreensStarted - 1).coerceAtLeast(0)
        super.onStop()
    }
}
