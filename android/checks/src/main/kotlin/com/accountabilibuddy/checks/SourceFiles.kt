package com.accountabilibuddy.checks

/** What the self-checks do when a source file they scan is missing: a FAIL line (once per path), never a silent empty text. */
object SourceFiles {
    private val reported = mutableSetOf<String>()

    /** Records the missing file as a failed check and returns null, so a caller can end its lookup with `?: SourceFiles.notFound(path)`. */
    fun notFound(path: String): String? {
        if (reported.add(path)) CheckReport.current?.check("source file not found: $path", false, "a self-check scans this source and cannot read it")
        return null
    }
}
