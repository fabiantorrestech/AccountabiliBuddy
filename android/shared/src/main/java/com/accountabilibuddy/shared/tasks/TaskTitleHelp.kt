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
     * no such "@" or when the rest has grown into the title ([keepsListOpen], the PC's `TaskLabelMentions.KeepsListOpen`).
     */
    fun labelToken(beforeCaret: String, labels: List<TaskLabel>): TaskLabelToken? {
        var at = beforeCaret.lastIndexOf('@')
        while (at > 0 && !isSpace(beforeCaret[at - 1])) at = beforeCaret.lastIndexOf('@', at - 1)
        if (at < 0) return null

        val query = beforeCaret.substring(at + 1)
        return if (keepsListOpen(query, labels)) TaskLabelToken(at, query) else null
    }

    /**
     * Whether the "@" list stays open for [query] (the text after the "@" up to the caret, spaces included); the PC's rule, character
     * for character. Open when: the query is empty; or it starts some live label's name; or every character is a letter, digit, "_",
     * "-" or combining mark; or it is a new name with spaces: it does not start with a space, its length without trailing spaces is at
     * most 40, it has at most 3 words, no "," and no word after the first that starts with "#". Otherwise closed.
     */
    fun keepsListOpen(query: String, labels: List<TaskLabel>): Boolean {
        if (query.isEmpty() || isPrefixOfLabel(query, labels) || query.all { isWordCharacter(it) }) return true

        val name = trimEndSpaces(query)
        val words = wordsOf(name)
        return !isSpace(query[0]) &&
            name.length <= MAX_NEW_NAME_LENGTH &&
            words.size <= MAX_NEW_NAME_WORDS &&
            !name.contains(',') &&
            words.drop(1).none { it[0] == '#' }
    }

    private fun isPrefixOfLabel(query: String, labels: List<TaskLabel>): Boolean =
        query.isNotEmpty() && labels.any { it.isLive && TaskNameFold.startsWith(it.name, query) }

    /** [text] without the spaces at its end (the PC's `TrimEnd()`). */
    internal fun trimEndSpaces(text: String): String {
        var end = text.length
        while (end > 0 && isSpace(text[end - 1])) end--
        return text.substring(0, end)
    }

    // The words of [text], split at white space, none empty (the PC's Split(null, RemoveEmptyEntries)).
    private fun wordsOf(text: String): List<String> {
        val words = ArrayList<String>()
        var from = -1
        for (i in 0..text.length) {
            val space = i == text.length || isSpace(text[i])
            if (!space && from < 0) from = i
            if (space && from >= 0) {
                words += text.substring(from, i)
                from = -1
            }
        }

        return words
    }

    // .NET's char.IsWhiteSpace: the separators (Zs, Zl, Zp) and the controls 9-13 and 133.
    private fun isSpace(c: Char): Boolean = c == ' ' || c in '\u0009'..'\u000D' || c == '\u0085' || Character.isSpaceChar(c)

    /** A label's mention in a typed title: from its "@" to [endExclusive] (past the name and one "," right after it). */
    private class Mention(val start: Int, val endExclusive: Int, val label: TaskLabel)

    // The mentions of live labels in [text], left to right and never overlapping: at each "@" that starts the text or follows white space,
    // the longest live label name that matches (without case) the text after it and is not followed by a word character.
    private fun mentions(text: String, labels: List<TaskLabel>): List<Mention> {
        val found = ArrayList<Mention>()
        var at = text.indexOf('@')
        while (at >= 0) {
            if (at == 0 || isSpace(text[at - 1])) {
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

    // The longest live label whose name follows the "@" without case and is not followed by a word character; of two of the same
    // length, the one with the lowest id (compared as lower-case text, ordinal) wins, as on the PC.
    private fun mentionAt(text: String, at: Int, labels: List<TaskLabel>): Mention? {
        var best: TaskLabel? = null
        for (candidate in labels) {
            if (!candidate.isLive || candidate.name.isEmpty()) continue
            val length = candidate.name.length
            if (best != null) {
                if (length < best.name.length) continue
                if (length == best.name.length && candidate.id.lowercase() >= best.id.lowercase()) continue
            }

            val end = at + 1 + length
            if (!TaskNameFold.matchesAt(text, at + 1, candidate.name)) continue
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

    /** [text] without the word [mark] ("#Release": a tag chip's ×), compared without case; the rest stays as typed. */
    fun without(text: String, mark: String): String {
        val pattern = UnicodePatterns.compile("(^|\\s)" + Pattern.quote(mark) + "(\\s+|$)", Pattern.CASE_INSENSITIVE or Pattern.UNICODE_CASE)
        // In the middle the space before it stays (one space between its neighbours); at the end nothing is left behind.
        return replace(pattern, text) { lead, after -> if (after.isEmpty()) "" else lead }.trimStart()
    }

    /**
     * [text] without the mentions of the label [labelId] (a label chip's ×): each from its "@" to the end of its name and the "," after
     * it, wherever it stands (also before punctuation: "@Deep Work, call Sam", "@Deep Work."). The spaces after a mention go with it,
     * the space before stays; at the end of the text nothing is left behind.
     */
    fun withoutLabel(text: String, labels: List<TaskLabel>, labelId: String): String {
        val result = StringBuilder()
        var from = 0
        for (mention in mentions(text, labels)) {
            if (!mention.label.id.equals(labelId, ignoreCase = true)) continue
            result.append(text, from, mention.start)
            var next = mention.endExclusive
            while (next < text.length && isSpace(text[next])) next++
            if (next == text.length) {
                while (result.isNotEmpty() && isSpace(result[result.length - 1])) result.setLength(result.length - 1)
            }

            from = next
        }

        result.append(text, from, text.length)
        return result.toString().trimStart()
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
