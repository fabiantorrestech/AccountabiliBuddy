package com.accountabilibuddy.checks

import com.accountabilibuddy.companion.essentials.EssentialsReturnRules
import com.accountabilibuddy.companion.essentials.EssentialsReturnRules.Conditions
import com.accountabilibuddy.companion.essentials.EssentialsReturnRules.Step

/** The Essentials return watch's decision at one tick (A5): what stops it, what makes it wait, when it reopens. */
fun essentialsReturnSelfCheck(report: CheckReport) {
    // Home pressed 3 s ago in a session, screen on and unlocked, nothing else going on, Usage access on.
    val home = Conditions(
        sessionRunning = true, lockMyPhoneLocks = false, essentialsOnScreen = false, awake = true, awakeForMs = 3_000L,
        inCall = false, emergency = false, lunch = false, workUse = false, ourScreenUp = false, usageAccess = true,
        msSinceLeft = 3_000L, openedEssentialFromScreen = false, attemptsThisAwake = 0,
    )
    fun decide(c: Conditions) = EssentialsReturnRules.decide(c)

    report.check("return: Home with Usage access reads the app in front", decide(home) == Step.CHECK_FRONT)
    report.check("return: the home screen in front reopens", EssentialsReturnRules.afterFront(false) == Step.REOPEN)
    report.check("return: an essential app in front waits", EssentialsReturnRules.afterFront(true) == Step.WAIT)
    report.check("return: keeps asking after a blocked start (Usage access)", decide(home.copy(attemptsThisAwake = 9)) == Step.CHECK_FRONT)

    report.check("return: the session ended stops it", decide(home.copy(sessionRunning = false)) == Step.STOP)
    report.check("return: LockMyPhone-Extended as the lock stops it", decide(home.copy(lockMyPhoneLocks = true)) == Step.STOP)
    report.check("return: LockMyPhone-Extended stops it even with the screen off", decide(home.copy(lockMyPhoneLocks = true, awake = false, awakeForMs = 0)) == Step.STOP)
    report.check("return: no session wins over everything", decide(home.copy(sessionRunning = false, inCall = true, awake = false)) == Step.STOP)

    report.check("return: another Essentials screen up waits", decide(home.copy(essentialsOnScreen = true)) == Step.WAIT)
    report.check("return: screen off waits (keeps watching)", decide(home.copy(awake = false, awakeForMs = 0)) == Step.WAIT)
    report.check("return: just unlocked waits a tick (the unlock shows it)", decide(home.copy(awakeForMs = 1_000L)) == Step.WAIT)
    report.check("return: a call waits", decide(home.copy(inCall = true)) == Step.WAIT)
    report.check("return: emergency phone time waits", decide(home.copy(emergency = true)) == Step.WAIT)
    report.check("return: lunch waits", decide(home.copy(lunch = true)) == Step.WAIT)
    report.check("return: need it for work waits", decide(home.copy(workUse = true)) == Step.WAIT)
    report.check("return: an alarm or Phone down of ours waits", decide(home.copy(ourScreenUp = true)) == Step.WAIT)
    report.check("return: not before about 3 s", decide(home.copy(msSinceLeft = 1_000L)) == Step.WAIT)

    val noUsage = home.copy(usageAccess = false)
    report.check("return: no Usage access reopens after about 3 s", decide(noUsage) == Step.REOPEN)
    report.check("return: no Usage access retries once", decide(noUsage.copy(attemptsThisAwake = 1)) == Step.REOPEN)
    report.check("return: no Usage access stops at two per screen-on", decide(noUsage.copy(attemptsThisAwake = 2)) == Step.WAIT)
    report.check("return: no Usage access waits 5 min after an essential app", decide(noUsage.copy(openedEssentialFromScreen = true, msSinceLeft = 299_000L)) == Step.WAIT)
    report.check("return: no Usage access reopens at 5 min after an essential app", decide(noUsage.copy(openedEssentialFromScreen = true, msSinceLeft = 300_000L)) == Step.REOPEN)
    report.check("return: an essential app opened with Usage access still reads the front", decide(home.copy(openedEssentialFromScreen = true)) == Step.CHECK_FRONT)
}
