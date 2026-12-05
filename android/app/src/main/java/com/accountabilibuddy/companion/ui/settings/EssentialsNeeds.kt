package com.accountabilibuddy.companion.ui.settings

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.accountabilibuddy.companion.CompanionApp
import com.accountabilibuddy.companion.nudge.Takeover
import com.accountabilibuddy.companion.ui.Need

/**
 * A number that goes up each time the app comes back to the front. Key a `remember` on it, so a permission turned on in
 * Android's settings shows as ready as soon as the user is back.
 */
@Composable
internal fun rememberResumeCount(): Int {
    var count by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { count++ }
    return count
}

/**
 * "Display over other apps": Android lets the app bring up the built-in Essentials and bedtime screens from the background
 * only with it. Null when LockMyPhone-Extended is the lock, because the built-in screen never shows then (ADR 73).
 */
internal fun overlayNeedForBuiltInScreen(context: Context): Need? {
    val app = context.applicationContext as CompanionApp
    if (app.lockScreen.usesLockMyPhone()) return null
    return Need("Display over other apps", Takeover.canShow(context)) {
        runCatching {
            context.startActivity(
                Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:${context.packageName}")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            )
        }
    }
}
