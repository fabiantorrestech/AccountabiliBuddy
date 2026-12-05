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
 * Each tick runs the cheap checks first ([EssentialsReturnRules.decide]) and reads the app in front only when they all pass.
 * It asks for the screen again at every tick until the screen is back (a start Android quietly blocked is retried), and stops:
 * - when the screen shows again ([stop] from the screen's resume);
 * - when the app itself closed the screen (lunch, [stop]);
 * - when the session ends;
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
    // forward). Own screens are left out by the reader, the home screen is not (it counts as not an essential).
    private const val FRONT_LOOKBACK_SECONDS = 3_600L

    private val main = Handler(Looper.getMainLooper())
    private var appContext: Context? = null
    private var running = false
    private var leftAtMs = 0L
    private var openedEssential = false
    private var awakeSinceMs: Long? = null
    private var attemptsThisAwake = 0
    private var front: Pair<String, String?>? = null
    private var frontCheckedAt: Instant? = null

    private val tick = Runnable { onTick() }

    /**
     * The session's Essentials screen went to the background (Home, Recents, an app opened from it, the screen off).
     * @param openedEssentialFromScreen an essential app or the dialer was opened from the screen.
     */
    fun start(context: Context, openedEssentialFromScreen: Boolean) {
        val app = context.applicationContext as CompanionApp
        // Nothing to come back to outside a session.
        if (EssentialsLaunch.runningSessionStart(app, TrustedTime.now()) == null) {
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
        attemptsThisAwake = 0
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
        val now = TrustedTime.now()

        val awake = isAwake(app)
        if (!awake) {
            awakeSinceMs = null
        } else if (awakeSinceMs == null) {
            // A new screen-on period.
            awakeSinceMs = nowMs
            attemptsThisAwake = 0
        }

        val sessionRunning = EssentialsLaunch.runningSessionStart(app, now) != null
        val usageAccess = PhoneUsageReader(app).hasAccess()
        val conditions = EssentialsReturnRules.Conditions(
            sessionRunning = sessionRunning,
            // Read only during a session (it asks the package manager); with no session the watch stops anyway.
            lockMyPhoneLocks = sessionRunning && SessionLock.lockMyPhoneLocks(app, now),
            essentialsOnScreen = app.essentialsOnScreen,
            awake = awake,
            awakeForMs = awakeSinceMs?.let { nowMs - it } ?: 0L,
            inCall = PhoneDownLaunch.inCall(app),
            emergency = app.emergency.isActive(now),
            lunch = app.lunch.isOnLunch(now),
            workUse = app.workUse.active(now) != null,
            ourScreenUp = app.ringOnScreen || app.phoneDownOnScreen,
            usageAccess = usageAccess,
            msSinceLeft = nowMs - leftAtMs,
            openedEssentialFromScreen = openedEssential,
            attemptsThisAwake = attemptsThisAwake,
        )

        var step = EssentialsReturnRules.decide(conditions)
        if (step == EssentialsReturnRules.Step.CHECK_FRONT) {
            step = EssentialsReturnRules.afterFront(essentialInFront(app))
        } else if (!usageAccess) {
            front = null
            frontCheckedAt = null
        }

        when (step) {
            EssentialsReturnRules.Step.STOP -> {
                Log.d(TAG, if (sessionRunning) "LockMyPhone-Extended is the lock: stopping" else "session over: stopping")
                stop()
                return
            }
            EssentialsReturnRules.Step.REOPEN -> {
                attemptsThisAwake++
                Log.i(TAG, "bringing Essentials back (attempt $attemptsThisAwake this screen-on)")
                // Not EssentialsLaunch.showEssentials: that sends LockMyPhone-Extended's hold again; the check above already ruled it out.
                Takeover.startFromBackground(app, EssentialsActivity.intent(app, EssentialsKind.Focus))
            }
            EssentialsReturnRules.Step.WAIT, EssentialsReturnRules.Step.CHECK_FRONT -> Unit
        }
        main.postDelayed(tick, EssentialsReturnRules.TICK_MS)
    }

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
