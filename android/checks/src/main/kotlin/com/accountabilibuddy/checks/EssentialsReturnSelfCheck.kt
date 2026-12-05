package com.accountabilibuddy.checks

import com.accountabilibuddy.companion.essentials.EssentialsReturnRules
import com.accountabilibuddy.companion.essentials.EssentialsReturnRules.Step

/** The Essentials return watch's decision at one tick (A5): what stops it, what makes it wait, when it reopens, and what it reads. */
fun essentialsReturnSelfCheck(report: CheckReport) {
    // Home pressed 3 s ago in a session with Essentials, screen on and unlocked, nothing else going on, Usage access on, the home screen in front.
    val home = FakeProbe()
    fun decide(p: FakeProbe, msSinceLeft: Long = 3_000L, opened: Boolean = false, attempts: Int = 0) =
        EssentialsReturnRules.decide(p, msSinceLeft, opened, attempts)

    report.check("return: Home with the home screen in front reopens", decide(home) == Step.REOPEN)
    report.check("return: an essential app, the dialer or the clock in front waits", decide(home.copy(essentialInFront = true)) == Step.WAIT)
    report.check("return: keeps asking after a blocked start (Usage access)", decide(home, attempts = 9) == Step.REOPEN)

    report.check("return: the session ended stops it", decide(home.copy(sessionWithEssentials = false)) == Step.STOP)
    report.check("return: a session without Essentials (switch off, ProductaBuddy profile) stops it", decide(home.copy(sessionWithEssentials = false, awakeForMs = 3_000L)) == Step.STOP)
    report.check("return: LockMyPhone-Extended as the lock stops it", decide(home.copy(lockMyPhoneLocks = true)) == Step.STOP)
    report.check("return: LockMyPhone-Extended is asked before any reopen", decide(home.copy(lockMyPhoneLocks = true, usageAccess = false)) == Step.STOP)

    report.check("return: another Essentials screen up waits", decide(home.copy(essentialsOnScreen = true)) == Step.WAIT)
    report.check("return: screen off waits (keeps watching)", decide(home.copy(awakeForMs = null)) == Step.WAIT)
    report.check("return: just unlocked waits a tick (the unlock shows it)", decide(home.copy(awakeForMs = 1_000L)) == Step.WAIT)
    report.check("return: the app's own screens wait (ending early, work use, Need my phone, alarms, Phone down)", decide(home.copy(ownScreenUp = true)) == Step.WAIT)
    report.check("return: a call waits", decide(home.copy(inCall = true)) == Step.WAIT)
    report.check("return: emergency phone time waits", decide(home.copy(emergency = true)) == Step.WAIT)
    report.check("return: lunch waits", decide(home.copy(lunch = true)) == Step.WAIT)
    report.check("return: need it for work waits", decide(home.copy(workUse = true)) == Step.WAIT)
    report.check("return: not before about 3 s", decide(home, msSinceLeft = 1_000L) == Step.WAIT)

    val noUsage = home.copy(usageAccess = false)
    report.check("return: no Usage access reopens after about 3 s", decide(noUsage) == Step.REOPEN)
    report.check("return: no Usage access retries once", decide(noUsage, attempts = 1) == Step.REOPEN)
    report.check("return: no Usage access stops at two tries", decide(noUsage, attempts = 2) == Step.WAIT)
    report.check("return: no Usage access waits 5 min after an essential app", decide(noUsage, msSinceLeft = 299_000L, opened = true) == Step.WAIT)
    report.check("return: no Usage access reopens at 5 min after an essential app", decide(noUsage, msSinceLeft = 300_000L, opened = true) == Step.REOPEN)
    report.check("return: an essential app opened with Usage access still reads the front", decide(home, opened = true) == Step.REOPEN)

    // Cheapest first: what each answer stops it from reading.
    val off = home.copy(awakeForMs = null)
    decide(off)
    report.check("return: screen off reads only the session and the screen", off.read == listOf("session", "awake"))
    val ended = home.copy(sessionWithEssentials = false)
    decide(ended)
    report.check("return: no session reads nothing else", ended.read == listOf("session"))
    val own = home.copy(ownScreenUp = true)
    decide(own)
    report.check("return: an own screen up never reads Usage access, lunch, emergency or work use",
        own.read.none { it in setOf("usageAccess", "front", "lunch", "emergency", "workUse", "call") })
    val all = home.copy()
    decide(all)
    report.check("return: the app in front is read last", all.read.last() == "front" && all.read.indexOf("usageAccess") == all.read.size - 2)
}

/** A phone with fixed answers that records what was asked, in order. */
private data class FakeProbe(
    val sessionWithEssentials: Boolean = true,
    val awakeForMs: Long? = 3_000L,
    val lockMyPhoneLocks: Boolean = false,
    val essentialsOnScreen: Boolean = false,
    val ownScreenUp: Boolean = false,
    val inCall: Boolean = false,
    val emergency: Boolean = false,
    val lunch: Boolean = false,
    val workUse: Boolean = false,
    val usageAccess: Boolean = true,
    val essentialInFront: Boolean = false,
) : EssentialsReturnRules.Probe {
    val read = mutableListOf<String>()
    override fun sessionWithEssentials() = sessionWithEssentials.also { read += "session" }
    override fun awakeForMs() = awakeForMs.also { read += "awake" }
    override fun lockMyPhoneLocks() = lockMyPhoneLocks.also { read += "lmp" }
    override fun essentialsOnScreen() = essentialsOnScreen.also { read += "onScreen" }
    override fun ownScreenUp() = ownScreenUp.also { read += "own" }
    override fun inCall() = inCall.also { read += "call" }
    override fun emergency() = emergency.also { read += "emergency" }
    override fun lunch() = lunch.also { read += "lunch" }
    override fun workUse() = workUse.also { read += "workUse" }
    override fun usageAccess() = usageAccess.also { read += "usageAccess" }
    override fun essentialInFront() = essentialInFront.also { read += "front" }
}
