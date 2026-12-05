package com.accountabilibuddy.companion.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.accountabilibuddy.companion.CompanionApp

/** What's new in 0.1.86 (AB-Improvements #40): say the headphones' name before auto-play starts the noise. */
@Composable
internal fun HeadphoneNameSetupPage() {
    val app = LocalContext.current.applicationContext as CompanionApp
    val settings by app.headphones.settings.collectAsState()
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Text("Say the headphones' name first", style = MaterialTheme.typography.headlineSmall)
        Text("When your focus headphones connect, the phone can say \"Noise on Pixel Buds\" in them before the noise starts, so you know which pair took it. It uses a voice installed on this phone, never an online one; without one, the noise just starts.")
        Text("Settings › Alerts & on-screen › Play when headphones connect. Give each pair a name to say there, or leave it blank for its own name.")
        OutlinedButton(
            onClick = { app.headphones.save(settings.copy(announceName = true)) },
            enabled = !settings.announceName,
        ) { Text(if (settings.announceName) "On" else "Turn it on") }
    }
}
