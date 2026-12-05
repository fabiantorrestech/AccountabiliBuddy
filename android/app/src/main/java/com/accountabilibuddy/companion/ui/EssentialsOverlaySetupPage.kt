package com.accountabilibuddy.companion.ui

import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.accountabilibuddy.companion.nudge.Takeover
import com.accountabilibuddy.companion.ui.settings.rememberResumeCount

/**
 * What's new in 0.1.87 (owner report, 2026-11-04): Essentials keeps trying to come back after Home or a swipe away from
 * Recents, which Android allows only with "Display over other apps". Shown only while the built-in screen is the lock.
 */
@Composable
internal fun EssentialsOverlaySetupPage() {
    val context = LocalContext.current
    // Read again when the user comes back from Android's settings.
    val resumes = rememberResumeCount()
    val allowed = remember(resumes) { Takeover.canShow(context) }
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Text("Essentials comes back after Home", style = MaterialTheme.typography.headlineSmall)
        Text(
            "During a session, Home or a swipe away in Recents no longer gets you out of the Essentials screen: it comes back " +
                "every few seconds until it's on screen again (never over a call, an essential app or this app's own screens).",
        )
        Text("Android lets the app bring it back only with \"Display over other apps\" on for AccountabiliBuddy.")
        OutlinedButton(
            onClick = {
                runCatching {
                    context.startActivity(
                        Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:${context.packageName}")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                    )
                }
            },
            enabled = !allowed,
        ) { Text(if (allowed) "Allowed" else "Allow") }
    }
}
