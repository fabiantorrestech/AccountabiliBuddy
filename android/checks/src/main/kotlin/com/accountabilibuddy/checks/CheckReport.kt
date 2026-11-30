package com.accountabilibuddy.checks

/** Collects PASS/FAIL lines in the same form as the C# check programs and prints the total. */
class CheckReport {
    private var passed = 0
    private var failed = 0
    private val results = mutableListOf<Pair<Boolean, String>>()

    init {
        current = this
    }

    fun check(name: String, ok: Boolean, detail: String = "") {
        println((if (ok) "PASS  " else "FAIL  ") + name + if (ok || detail.isEmpty()) "" else "  -- $detail")
        results += ok to name
        if (ok) passed++ else failed++
    }

    val allPassed: Boolean get() = failed == 0

    fun printTotal() = println("$passed/${passed + failed} passed")

    /** One `PASS <name>` or `FAIL <name>` line per result, in run order, so two runs can be diffed name by name. */
    fun resultLines(): List<String> = results.map { (ok, name) -> (if (ok) "PASS " else "FAIL ") + name }

    companion object {
        /** The report of this run; source-file lookups that find nothing fail on it (see [SourceFiles]). */
        var current: CheckReport? = null
            private set
    }
}
