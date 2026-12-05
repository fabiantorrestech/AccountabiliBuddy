using AccountabiliBuddy.Core.Domain;

namespace AccountabiliBuddy.Core.Tasks;

/// <summary>An existing label named after an "@" in a typed title: where the "@" is and how many characters the mention covers ("@", the name and a "," right after it).</summary>
public sealed record TaskLabelMention(TaskLabel Label, int Start, int Length)
{
    /// <summary>The index just after the mention.</summary>
    public int End => Start + Length;
}
