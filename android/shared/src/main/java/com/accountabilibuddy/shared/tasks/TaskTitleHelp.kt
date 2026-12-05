package com.accountabilibuddy.shared.tasks

import com.accountabilibuddy.shared.sync.TaskLabels
import java.util.regex.Pattern

/**
 * The Add sheet's reading of a typed title (round 2 R7.3b; board Tasks-Phone-Add; the PC's `TaskTitleHelp.Parse`): "@work" names the
 * label when one has that name (any other "@word" stays text), "#home" is a tag; both leave the title, whose spaces are tidied.
 * A label's name may hold spaces ("@Deep Work"): at each "@" that starts the text or follows a space, the longest live label whose name
 * matches the text after it (without case) is the mention, provided no letter, digit, "_" or "-" follows it (so "@Deep Workshop" is
 * not "Deep Work"); one "," right after the mention goes with it ("@Deep Work, call Sam").
 * And the soft limit's counter (60 characters, shown from 50). Rule-based and local; none of it blocks adding a task.
 */
object TaskTitleHelp {
    const val SOFT_LIMIT = 60
    const val COUNTER_FROM = 50
    private const val MAX_NEW_NAME_WORDS = 3
    private const val MAX_NEW_NAME_LENGTH = 40

    // Unicode word characters, as .NET's \w (UnicodePatterns: Android has them without the flag and refuses it, AB-Bugs #28).
    private val tagWord = UnicodePatterns.compile("(^|\\s)#([\\w-]+)")
    private val hashWord = UnicodePatterns.compile("(^|\\s)#\\S")
    private val spaces = UnicodePatterns.compile("\\s+")

    fun parse(text: String, labels: List<TaskLabel>): TaskTypedTitle {
        var label: String? = null
        val withoutMentions = StringBuilder()
        var from = 0
        for (mention in mentions(text, labels)) {
            withoutMentions.append(text, from, mention.start)
            from = mention.endExclusive
            if (label == null) label = mention.label.id
        }

        withoutMentions.append(text, from, text.length)
        var rest = withoutMentions.toString()
        val tags = ArrayList<String>()
        rest = replace(tagWord, rest) { lead, word ->
            tags += word
            lead
        }
        return TaskTypedTitle(spaces.matcher(rest).replaceAll(" ").trim(), label, TaskLabels.clean(tags).orEmpty())
    }

    /**
     * The places of the "@label" and "#tag" words [parse] takes out of [text], for the field to tint them: each from its "@" or "#"
     * to the end of the word (a label's mention: to the end of its name, and the "," after it).
     */
    fun marks(text: String, labels: List<TaskLabel>): List<IntRange> {
        val found = ArrayList<IntRange>()
        for (mention in mentions(text, labels)) found += mention.start until mention.endExclusive

        val tag = tagWord.matcher(text)
        while (tag.find()) found += tag.start(2) - 1 until tag.end(2)
        return found.sortedBy { it.first }
    }

    /**
     * The "@" token being typed, for the label suggestions: [beforeCaret] is the text up to the caret; the token runs from its last "@" that
     * starts the text or follows a space to the caret, spaces included (a label's name may hold them). Null (no suggestions) when there is
     * no such "@", when a "#word" comes after it (the tag wins), or when the rest has grown into the title: the list stays open while the
     * query is the start of some live label's name, or one word, or a new name of at most 3 words and 40 characters with no comma.
     */
    fun labelToken(beforeCaret: String, labels: List<TaskLabel>): TaskLabelToken? {
        var at = beforeCaret.lastIndexOf('@')
        while (at > 0 && !beforeCaret[at - 1].isWhitespace()) at = beforeCaret.lastIndexOf('@', at - 1)
        if (at < 0) return null

        val query = beforeCaret.substring(at + 1)
        if (hashWord.matcher(query).find()) return null

        val startsSome = labels.any { it.isLive && it.name.startsWith(query, ignoreCase = true) }
        val words = spaces.split(query.trim()).count { it.isNotEmpty() }
        val oneWord = query.none { it.isWhitespace() }
        val newName = words <= MAX_NEW_NAME_WORDS && query.length <= MAX_NEW_NAME_LENGTH && !query.contains(',')
        return if (startsSome || oneWord || newName) TaskLabelToken(at, query) else null
    }

    /** A label's mention in a typed title: from its "@" to [endExclusive] (past the name and one "," right after it). */
    private class Mention(val start: Int, val endExclusive: Int, val label: TaskLabel)

    // The mentions of live labels in [text], left to right and never overlapping: at each "@" that starts the text or follows white space,
    // the longest live label name that matches (without case) the text after it and is not followed by a word character.
    private fun mentions(text: String, labels: List<TaskLabel>): List<Mention> {
        val found = ArrayList<Mention>()
        var at = text.indexOf('@')
        while (at >= 0) {
            if (at == 0 || text[at - 1].isWhitespace()) {
                val mention = mentionAt(text, at, labels)
                if (mention != null) {
                    found += mention
                    at = text.indexOf('@', mention.endExclusive)
                    continue
                }
            }

            at = text.indexOf('@', at + 1)
        }

        return found
    }

    private fun mentionAt(text: String, at: Int, labels: List<TaskLabel>): Mention? {
        var best: TaskLabel? = null
        for (candidate in labels) {
            if (!candidate.isLive || candidate.name.isEmpty()) continue
            if (best != null && candidate.name.length <= best.name.length) continue
            val end = at + 1 + candidate.name.length
            if (!text.regionMatches(at + 1, candidate.name, 0, candidate.name.length, ignoreCase = true)) continue
            if (end < text.length && isWordCharacter(text[end])) continue
            best = candidate
        }

        if (best == null) return null
        var end = at + 1 + best.name.length
        if (end < text.length && text[end] == ',') end++
        return Mention(at, end, best)
    }

    // What .NET's \w and the "-" of a tag word count as part of a word.
    private fun isWordCharacter(c: Char): Boolean =
        Character.isLetterOrDigit(c) || c == '_' || c == '-' || Character.getType(c) == Character.NON_SPACING_MARK.toInt()

    /** [text] without the word [mark] ("@ePT", "#Release": a chip's ×), compared without case; the rest stays as typed. */
    fun without(text: String, mark: String): String {
        val pattern = UnicodePatterns.compile("(^|\\s)" + Pattern.quote(mark) + "(\\s+|$)", Pattern.CASE_INSENSITIVE or Pattern.UNICODE_CASE)
        // In the middle the space before it stays (one space between its neighbours); at the end nothing is left behind.
        return replace(pattern, text) { lead, after -> if (after.isEmpty()) "" else lead }.trimStart()
    }

    /** The counter under the field: "52 / 60" from 50 characters of title on; null before. */
    fun counter(title: String): String? = if (title.length >= COUNTER_FROM) "${title.length} / $SOFT_LIMIT" else null

    /** Whether the title is past the soft limit (the counter turns amber; adding still works). */
    fun isLong(title: String): Boolean = title.length > SOFT_LIMIT

    // Replaces each match by what [with] gives for its leading space and its word; null leaves the match as it is.
    private fun replace(pattern: Pattern, text: String, with: (String, String) -> String?): String {
        val matcher = pattern.matcher(text)
        val result = StringBuilder()
        var from = 0
        while (matcher.find()) {
            result.append(text, from, matcher.start())
            val word = if (matcher.groupCount() >= 2) matcher.group(2).orEmpty() else ""
            result.append(with(matcher.group(1).orEmpty(), word) ?: matcher.group())
            from = matcher.end()
        }

        result.append(text, from, text.length)
        return result.toString()
    }
}
