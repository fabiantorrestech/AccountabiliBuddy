package com.accountabilibuddy.shared.tasks

/**
 * Name comparison without case, the same on the phone and the PC (a label's name against typed text): one UTF-16 character at a time,
 * equal when their upper-case forms are equal or their lower-case forms are (the PC's `char.ToUpperInvariant` / `ToLowerInvariant`).
 * No full-string case folding (so "ß" is not "SS"), and the two sides always have the same length.
 */
internal object TaskNameFold {
    fun sameChar(a: Char, b: Char): Boolean =
        Character.toUpperCase(a) == Character.toUpperCase(b) || Character.toLowerCase(a) == Character.toLowerCase(b)

    /** Whether [text] holds [part] at [at] (the whole of [part] must fit inside [text]). */
    fun matchesAt(text: String, at: Int, part: String): Boolean {
        if (at < 0 || at + part.length > text.length) return false
        for (i in part.indices) {
            if (!sameChar(text[at + i], part[i])) return false
        }

        return true
    }

    fun startsWith(text: String, prefix: String): Boolean = matchesAt(text, 0, prefix)

    fun equals(first: String, second: String): Boolean = first.length == second.length && matchesAt(first, 0, second)

    fun contains(text: String, part: String): Boolean {
        for (at in 0..text.length - part.length) {
            if (matchesAt(text, at, part)) return true
        }

        return false
    }
}
