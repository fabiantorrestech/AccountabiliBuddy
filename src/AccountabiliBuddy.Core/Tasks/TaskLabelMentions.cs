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
                || (best is not null && label.Name.Length <= best.Name.Length)
                || string.Compare(text, at + 1, label.Name, 0, label.Name.Length, StringComparison.OrdinalIgnoreCase) != 0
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
        return query.Length > 0 && labels.Any(label => label.IsLive && label.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase));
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

    private static bool IsNameChar(char c)
    {
        return char.IsLetterOrDigit(c) || c == '_' || c == '-';
    }
}
