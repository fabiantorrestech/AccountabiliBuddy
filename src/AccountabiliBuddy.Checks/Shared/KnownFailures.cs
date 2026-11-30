namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// Checks that fail because they found a real bug, not because they are stale. The bug is reported (Bugs &amp; Fixes Backlog) and not
/// fixed here; the check stays as written and the runner reports it as KNOWN, never as a pass. Key: "area/check name".
/// </summary>
internal static class KnownFailures
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };
}
