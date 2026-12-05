package com.accountabilibuddy.companion.essentials

/**
 * What the Essentials return watch ([EssentialsReturnWatch]) does at each tick. Pure: the caller reads the phone and passes
 * what it found; nothing here reads a clock or Android.
 *
 * The gates run cheapest first. Only when every cheap gate passes does the caller read the app in front (Usage access), and
 * only then is [afterFront] asked.
 */
object EssentialsReturnRules {
    /** How often the watch ticks, and how soon after Essentials went away it may come back. */
    const val TICK_MS = 3_000L

    /** Home brings it back at the first tick, about [TICK_MS] after leaving (a little less, so a tick that runs a moment early still counts). */
    const val RETURN_AFTER_MS = 2_500L

    /** Without Usage access, after an essential app was opened from the screen: the screen comes back this long after leaving. */
    const val NO_USAGE_AFTER_ESSENTIAL_MS = 5 * 60_000L

    /**
     * The screen must have been on and unlocked this long first. Ticks are [TICK_MS] apart, so this is one tick: the unlock
     * path ([EssentialsLaunch.onUnlock]) shows the screen itself, and the watch doesn't race it.
     */
    const val AWAKE_SETTLE_MS = 2_500L

    /** Without Usage access: one attempt per screen-on period, plus one retry when the screen didn't appear. */
    const val NO_USAGE_ATTEMPTS_PER_AWAKE = 2

    enum class Step {
        /** The watch ends: the session is over, or LockMyPhone-Extended is the lock (the built-in screen never shows then). */
        STOP,

        /** Not now; look again at the next tick. */
        WAIT,

        /** Every cheap gate passed and Usage access is on: read the app in front, then ask [afterFront]. */
        CHECK_FRONT,

        /** Bring the Essentials screen back. */
        REOPEN,
    }

    /**
     * What the phone looks like at one tick.
     *
     * @param essentialsOnScreen an Essentials screen is up (the session's own screen stops the watch when it shows; this is
     *   another one, e.g. the 1-minute test).
     * @param awake the screen is on and the phone unlocked.
     * @param awakeForMs how long it has been awake (0 when not).
     * @param ourScreenUp another of this app's full-screen screens is up: a ringing alarm or timer, or Phone down.
     * @param msSinceLeft how long ago Essentials went away (when the watch started).
     * @param openedEssentialFromScreen Essentials went away because an essential app (or the dialer) was opened from it.
     * @param attemptsThisAwake how many times the screen was asked back in this screen-on period.
     */
    data class Conditions(
        val sessionRunning: Boolean,
        val lockMyPhoneLocks: Boolean,
        val essentialsOnScreen: Boolean,
        val awake: Boolean,
        val awakeForMs: Long,
        val inCall: Boolean,
        val emergency: Boolean,
        val lunch: Boolean,
        val workUse: Boolean,
        val ourScreenUp: Boolean,
        val usageAccess: Boolean,
        val msSinceLeft: Long,
        val openedEssentialFromScreen: Boolean,
        val attemptsThisAwake: Int,
    )

    fun decide(c: Conditions): Step = when {
        // The session ended: nothing to come back to.
        !c.sessionRunning -> Step.STOP
        // Hard rule (ADR 73): with LockMyPhone-Extended as the lock, the built-in screen never shows.
        c.lockMyPhoneLocks -> Step.STOP
        c.essentialsOnScreen -> Step.WAIT
        // Screen off or locked: the unlock brings it back (or this watch, once the phone has been awake a moment).
        !c.awake || c.awakeForMs < AWAKE_SETTLE_MS -> Step.WAIT
        // Never over a call (ringing too), emergency phone time, lunch, "Need it for work", or an alarm or Phone down of ours.
        c.inCall || c.emergency || c.lunch || c.workUse || c.ourScreenUp -> Step.WAIT
        c.msSinceLeft < RETURN_AFTER_MS -> Step.WAIT
        c.usageAccess -> Step.CHECK_FRONT
        // Without Usage access the app in front can't be known: after an essential app was opened from the screen, it waits 5 minutes.
        c.openedEssentialFromScreen && c.msSinceLeft < NO_USAGE_AFTER_ESSENTIAL_MS -> Step.WAIT
        c.attemptsThisAwake >= NO_USAGE_ATTEMPTS_PER_AWAKE -> Step.WAIT
        else -> Step.REOPEN
    }

    /** With Usage access, after [decide] said [Step.CHECK_FRONT]: never over an essential app, the dialer or the clock. */
    fun afterFront(essentialInFront: Boolean): Step = if (essentialInFront) Step.WAIT else Step.REOPEN
}
