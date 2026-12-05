package com.accountabilibuddy.companion.essentials

/**
 * What the Essentials return watch ([EssentialsReturnWatch]) does at each tick. Pure: everything it needs about the phone is
 * read through a [Probe], one question at a time and cheapest first, and only as far as the answer needs. Nothing here reads a
 * clock or Android.
 */
object EssentialsReturnRules {
    /** How often the watch ticks. */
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

    /** Without Usage access: up to two tries each time Essentials is left (one, plus a retry when the screen didn't appear). */
    const val NO_USAGE_ATTEMPTS = 2

    enum class Step {
        /**
         * The watch ends: the session is over, Essentials isn't part of it (the "During focus sessions" switch is off, or a
         * ProductaBuddy session's profile has none), or LockMyPhone-Extended is the lock (the built-in screen never shows then).
         */
        STOP,

        /** Not now; look again at the next tick. */
        WAIT,

        /** Bring the Essentials screen back. */
        REOPEN,
    }

    /** The phone, asked one thing at a time. Each answer is read only when the rule gets that far. */
    interface Probe {
        /** A session runs and Essentials is part of it ([EssentialsLaunch.essentialsOnUnlock]). */
        fun sessionWithEssentials(): Boolean

        /** How long the screen has been on and the phone unlocked; null while it's off or locked. */
        fun awakeForMs(): Long?

        /** LockMyPhone-Extended is the lock for this session (asks the package manager). */
        fun lockMyPhoneLocks(): Boolean

        /** An Essentials screen is up (the session's own screen stops the watch when it shows; this is another one, e.g. the 1-minute test). */
        fun essentialsOnScreen(): Boolean

        /**
         * One of this app's own screens is in front: the app itself (ending early is there), "Need it for work", "Need my phone",
         * a ringing alarm or timer, Phone down or the work card. The usage log leaves this app out, so it is asked here.
         */
        fun ownScreenUp(): Boolean

        /** A call, ringing too. */
        fun inCall(): Boolean

        fun emergency(): Boolean

        fun lunch(): Boolean

        /** "Need it for work" runs. */
        fun workUse(): Boolean

        fun usageAccess(): Boolean

        /** An essential app (or its allowed screen), the dialer or the clock in front (reads the usage log; asked last). */
        fun essentialInFront(): Boolean
    }

    /**
     * @param msSinceLeft how long ago Essentials went away (when the watch started).
     * @param openedEssentialFromScreen Essentials went away because an essential app (or the dialer) was opened from it.
     * @param attempts how many times the screen was asked back since it was left.
     */
    fun decide(probe: Probe, msSinceLeft: Long, openedEssentialFromScreen: Boolean, attempts: Int): Step {
        // The session ended, or Essentials isn't part of it: nothing to come back to.
        if (!probe.sessionWithEssentials()) return Step.STOP
        // Screen off or locked: the unlock brings it back (or this watch, once the phone has been awake a moment). Nothing else
        // is asked while the screen is off.
        val awakeFor = probe.awakeForMs() ?: return Step.WAIT
        if (awakeFor < AWAKE_SETTLE_MS) return Step.WAIT
        // Hard rule (ADR 73): with LockMyPhone-Extended as the lock, the built-in screen never shows. Asked before any reopen.
        if (probe.lockMyPhoneLocks()) return Step.STOP
        if (probe.essentialsOnScreen()) return Step.WAIT
        // Never over this app's own screens, a call, emergency phone time, lunch or "Need it for work".
        if (probe.ownScreenUp() || probe.inCall() || probe.emergency() || probe.lunch() || probe.workUse()) return Step.WAIT
        if (msSinceLeft < RETURN_AFTER_MS) return Step.WAIT
        if (probe.usageAccess()) return if (probe.essentialInFront()) Step.WAIT else Step.REOPEN
        // Without Usage access the app in front can't be known: after an essential app was opened from the screen, it waits 5 minutes.
        if (openedEssentialFromScreen && msSinceLeft < NO_USAGE_AFTER_ESSENTIAL_MS) return Step.WAIT
        if (attempts >= NO_USAGE_ATTEMPTS) return Step.WAIT
        return Step.REOPEN
    }
}
