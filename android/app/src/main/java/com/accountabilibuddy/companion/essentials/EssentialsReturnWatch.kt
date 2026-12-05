package com.accountabilibuddy.companion.essentials

import android.app.KeyguardManager
import android.content.Context
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import com.accountabilibuddy.companion.CompanionApp
import com.accountabilibuddy.companion.guidance.TrustedTime
import com.accountabilibuddy.companion.nudge.Takeover
import com.accountabilibuddy.companion.placement.PhoneDownLaunch
import com.accountabilibuddy.companion.usage.PhoneUsageReader
import java.time.Duration
import java.time.Instant

/**
 * Brings the session's Essentials screen back after Home, Recents or a swipe away (owner report, 2026-11-04). App-scoped, so
 * it outlives the screen: a Recents swipe destroys the screen, not this watch. Modelled on [Takeover.watchUnanswered].
 *
 * It starts when the session's Essentials screen goes to the background ([start]) and ticks every
 * [EssentialsReturnRules.TICK_MS] on the main looper (a Handler: no wake lock, no alarm; it doesn't tick while the CPU sleeps).
 * Each tick asks [EssentialsReturnRules.decide], which reads the phone through [TickProbe] cheapest first and only as far as
 * it needs (the app in front last). It asks for the screen again at every tick until the screen is back (a start Android
 * quietly blocked is retried), and stops:
 * - when the screen shows again ([stop] from the screen's resume);
 * - when the app itself closed the screen (lunch, [stop]);
 * - when the session ends, or Essentials isn't part of it;
 * - when LockMyPhone-Extended is the lock (ADR 73: the built-in screen never shows then).
 *
 * With the screen off it keeps ticking (only the cheap checks), because the unlock path may be off or blocked.
 *
 * Main thread only (the screen's lifecycle calls [start] and [stop]; the ticks run on the main looper).
 */
object EssentialsReturnWatch {
    private const val TAG = "EssentialsReturn"

    // The app in front that came forward last. The usage log only holds the moment an app came forward, so the first read
    // looks back an hour; after that only the time since the last read (the last answer stands until something else comes
    // forward). Own screens are left out by the reader (they are asked through the app's flags), the home screen is not (it
    // counts as not an essential).
    private const val FRONT_LOOKBACK_SECONDS = 3_600L

    private val main = Handler(Looper.getMainLooper())
    private var appContext: Context? = null
    private var running = false
    private var leftAtMs = 0L
    private var openedEssential = false
    private var awakeSinceMs: Long? = null
    private var attempts = 0
    private var front: Pair<String, String?>? = null
    private var frontCheckedAt: Instant? = null

    private val tick = Runnable { onTick() }

    /**
     * The session's Essentials screen went to the background (Home, Recents, an app opened from it, the screen off).
     * @param openedEssentialFromScreen an essential app or the dialer was opened from the screen.
     */
    fun start(context: Context, openedEssentialFromScreen: Boolean) {
        val app = context.applicationContext as CompanionApp
        // Nothing to come back to outside a session, or in one without Essentials. Phone down came up over the screen: it is the
        // session's screen then and brings itself back ([PhoneDownLaunch.scheduleReopen]).
        if (!sessionWithEssentials(app, TrustedTime.now()) || app.phoneDownOnScreen) {
            stop()
            return
        }

        appContext = app
        main.removeCallbacks(tick)
        running = true
        val nowMs = SystemClock.elapsedRealtime()
        leftAtMs = nowMs
        openedEssential = openedEssentialFromScreen
        awakeSinceMs = if (isAwake(app)) nowMs else null
        attempts = 0
        // A fresh look at the usage log for this time away.
        front = null
        frontCheckedAt = null
        main.postDelayed(tick, EssentialsReturnRules.TICK_MS)
        Log.d(TAG, "watching (opened an essential: $openedEssentialFromScreen)")
    }

    /** The screen is back, or the app itself closed it: no more ticks. */
    fun stop() {
        main.removeCallbacks(tick)
        if (running) Log.d(TAG, "stopped")
        running = false
    }

    private fun onTick() {
        val app = appContext as? CompanionApp ?: return stop()
        if (!running) return
        val nowMs = SystemClock.elapsedRealtime()

        // The screen-on period is followed at every tick (cheap), whatever the rules ask.
        if (!isAwake(app)) awakeSinceMs = null else if (awakeSinceMs == null) awakeSinceMs = nowMs

        val probe = TickProbe(app, TrustedTime.now(), nowMs)
        when (EssentialsReturnRules.decide(probe, nowMs - leftAtMs, openedEssential, attempts)) {
            EssentialsReturnRules.Step.STOP -> {
                Log.d(TAG, "session over, no Essentials in it, or LockMyPhone-Extended is the lock: stopping")
                stop()
                return
            }
            EssentialsReturnRules.Step.REOPEN -> {
                attempts++
                Log.i(TAG, "bringing Essentials back (attempt $attempts)")
                // Not EssentialsLaunch.showEssentials: that sends LockMyPhone-Extended's hold again; the rules already ruled it out.
                Takeover.startFromBackground(app, EssentialsActivity.intent(app, EssentialsKind.Focus))
            }
            EssentialsReturnRules.Step.WAIT -> Unit
        }
        main.postDelayed(tick, EssentialsReturnRules.TICK_MS)
    }

    /** The phone at one tick, each answer read only when the rules ask for it. */
    private class TickProbe(private val app: CompanionApp, private val now: Instant, private val nowMs: Long) : EssentialsReturnRules.Probe {
        override fun sessionWithEssentials() = sessionWithEssentials(app, now)
        override fun awakeForMs() = awakeSinceMs?.let { nowMs - it }
        override fun lockMyPhoneLocks() = SessionLock.lockMyPhoneLocks(app, now)
        override fun essentialsOnScreen() = app.essentialsOnScreen
        override fun ownScreenUp() = app.appOnScreen || app.chooserOnScreen || app.ringOnScreen || app.phoneDownOnScreen || app.nudgeOnScreen
        override fun inCall() = PhoneDownLaunch.inCall(app)
        override fun emergency() = app.emergency.isActive(now)
        override fun lunch() = app.lunch.isOnLunch(now)
        override fun workUse() = app.workUse.active(now) != null
        override fun usageAccess(): Boolean {
            val access = PhoneUsageReader(app).hasAccess()
            // Taken away after a read: the remembered answer is stale and nothing can refresh it.
            if (!access) {
                front = null
                frontCheckedAt = null
            }
            return access
        }
        override fun essentialInFront() = essentialInFront(app)
    }

    // A session runs and Essentials is part of it (the "During focus sessions" switch; a ProductaBuddy session's profile).
    private fun sessionWithEssentials(app: CompanionApp, now: Instant): Boolean =
        EssentialsLaunch.runningSessionStart(app, now) != null && EssentialsLaunch.essentialsOnUnlock(app, now)

    // An essential app (whole, or the allowed screen of it), the phone's dialer or its clock in front.
    private fun essentialInFront(app: CompanionApp): Boolean {
        // Usage events carry the system clock's times, so the system clock is used here (not trusted time).
        val now = Instant.now()
        val sinceLast = frontCheckedAt?.let { Duration.between(it, now).seconds + 1 }
        val fresh = sinceLast == null || sinceLast < 0 || sinceLast > FRONT_LOOKBACK_SECONDS
        if (fresh) front = null
        val lookback = if (fresh) FRONT_LOOKBACK_SECONDS else sinceLast!!
        PhoneUsageReader(app).foregroundApp(now, lookback)?.let { front = it }
        frontCheckedAt = now
        val (packageName, screen) = front ?: return false
        return app.essentialsOf(EssentialsKind.Focus).isAllowed(packageName, screen) || Takeover.isDialerOrClock(app, packageName)
    }

    // Screen on and unlocked.
    private fun isAwake(context: Context): Boolean =
        context.getSystemService(PowerManager::class.java).isInteractive && !context.getSystemService(KeyguardManager::class.java).isKeyguardLocked
}
