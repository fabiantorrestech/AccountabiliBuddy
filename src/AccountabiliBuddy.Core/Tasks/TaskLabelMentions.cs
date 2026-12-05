using System.Globalization;
using AccountabiliBuddy.Core.Domain;

namespace AccountabiliBuddy.Core.Tasks;

/// <summary>
/// "@label" in a typed title, where a label's name may hold spaces ("Work - ePT"): finding the mention being typed, matching typed
/// text to the longest existing label, and the rule that decides whether the add box's "@" list is still taking the name or the
/// words after "@" are the title again. Pure text rules (no UI); the phone's twin should give the same results.
/// </summary>
public static class TaskLabelMentions
{
    /// <summary>The most words a NEW label name may have while the "@" list still offers to create it.</summary>
    public const int MaxNewNameWords = 3;

    /// <summary>The most characters a NEW label name may have while the "@" list still offers to create it.</summary>
    public const int MaxNewNameLength = 40;

    /// <summary>The index of the last "@" that starts a word (at the start or after whitespace) in <paramref name="text"/>; -1 when none.</summary>
    public static int LastMentionStart(string text)
    {
        for (int i = text.Length - 1; i >= 0; i--)
        {
            if (text[i] == '@' && (i == 0 || char.IsWhiteSpace(text[i - 1])))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The longest live label whose name follows the "@" at <paramref name="at"/> (case-insensitive) and ends at a word boundary: the
    /// end of the text, whitespace or punctuation, but not another letter, digit, "_" or "-" ("@Deep Workshop" is not "Deep Work").
    /// A single "," right after the name belongs to the mention (it ends the name: "@Deep Work, then"). Null when none matches.
    /// </summary>
    public static TaskLabelMention? Match(string text, int at, IReadOnlyList<TaskLabel> labels)
    {
        if (at < 0 || at >= text.Length || text[at] != '@' || (at > 0 && !char.IsWhiteSpace(text[at - 1])))
        {
            return null;
        }

        TaskLabel? best = null;
        foreach (TaskLabel label in labels)
        {
            int end = at + 1 + label.Name.Length;
            if (!label.IsLive || label.Name.Length == 0 || end > text.Length
                || (best is not null && !IsBetterMatch(label, best))
                || !HasPrefixAt(text, at + 1, label.Name)
                || (end < text.Length && IsNameChar(text[end])))
            {
                continue;
            }

            best = label;
        }

        if (best is null)
        {
            return null;
        }

        int length = 1 + best.Name.Length;
        if (at + length < text.Length && text[at + length] == ',')
        {
            length++;
        }

        return new TaskLabelMention(best, at, length);
    }

    /// <summary>Whether <paramref name="query"/> (the text after "@", spaces included) starts some live label's name (case-insensitive).</summary>
    public static bool IsPrefixOfLabel(string query, IReadOnlyList<TaskLabel> labels)
    {
        return query.Length > 0 && labels.Any(label => label.IsLive && HasPrefixAt(label.Name, 0, query));
    }

    /// <summary>
    /// Whether the "@" list stays open for <paramref name="query"/> (the text from after "@" to the caret, spaces included). "The
    /// list decides": spaces never end a name by themselves.
    /// <list type="number">
    /// <item>The query starts an existing label's name ("Work - e" for "Work - ePT"): open, however many words.</item>
    /// <item>One word of letters, digits, "_" and "-", or nothing yet: open (it narrows the list or offers to create the label).</item>
    /// <item>Otherwise it is a new name with spaces: open (offering 'Create label') while it has at most
    /// <see cref="MaxNewNameWords"/> words and <see cref="MaxNewNameLength"/> characters (trailing space ignored), does not start with
    /// a space and holds no "," (a comma ends the name) and no "#tag" word. Past that the list closes and the words are the title.</item>
    /// </list>
    /// Enter, Tab or a click on an entry picks; Esc closes the list; the caret leaving the word closes it too.
    /// </summary>
    public static bool KeepsListOpen(string query, IReadOnlyList<TaskLabel> labels)
    {
        if (query.Length == 0 || IsPrefixOfLabel(query, labels) || query.All(IsNameChar))
        {
            return true;
        }

        string name = query.TrimEnd();
        return !char.IsWhiteSpace(query[0])
            && name.Length <= MaxNewNameLength
            && name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= MaxNewNameWords
            && !name.Contains(',')
            && !name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).Any(word => word[0] == '#');
    }

    /// <summary>
    /// Case-insensitive character match, the same rule as the phone's: equal after upper-casing or after lower-casing (invariant culture),
    /// one UTF-16 character at a time.
    /// </summary>
    public static bool SameChar(char a, char b)
    {
        return char.ToUpperInvariant(a) == char.ToUpperInvariant(b) || char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
    }

    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> are the same name, case folded as <see cref="SameChar"/>.</summary>
    public static bool SameName(string a, string b)
    {
        return a.Length == b.Length && HasPrefixAt(a, 0, b);
    }

    /// <summary>Whether <paramref name="name"/> starts with <paramref name="part"/>, case folded as <see cref="SameChar"/>.</summary>
    public static bool NameStartsWith(string name, string part)
    {
        return HasPrefixAt(name, 0, part);
    }

    /// <summary>Whether <paramref name="name"/> holds <paramref name="part"/> anywhere, case folded as <see cref="SameChar"/>.</summary>
    public static bool NameContains(string name, string part)
    {
        for (int i = 0; i + part.Length <= name.Length; i++)
        {
            if (HasPrefixAt(name, i, part))
            {
                return true;
            }
        }

        return false;
    }

    // Whether text, from index start, begins with prefix (case folded as SameChar).
    private static bool HasPrefixAt(string text, int start, string prefix)
    {
        if (start + prefix.Length > text.Length)
        {
            return false;
        }

        for (int i = 0; i < prefix.Length; i++)
        {
            if (!SameChar(text[start + i], prefix[i]))
            {
                return false;
            }
        }

        return true;
    }

    // The longer name wins; two names of the same length (differing only in case) go to the lowest id (ordinal compare of its text, as on the phone).
    private static bool IsBetterMatch(TaskLabel candidate, TaskLabel best)
    {
        return candidate.Name.Length > best.Name.Length
            || (candidate.Name.Length == best.Name.Length && string.CompareOrdinal(candidate.Id.ToString(), best.Id.ToString()) < 0);
    }

    private static bool IsNameChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_' || c == '-' || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
    }
}
