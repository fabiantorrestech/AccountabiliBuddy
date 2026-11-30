namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// Where every check reports. Static on purpose: the ported checks call <c>Check(name, ok, detail)</c> thousands of times from plain
/// static methods (<c>using static</c> this class), so the runner sets the area before it runs one and reads the results after.
/// </summary>
internal static class CheckLog
{
    private static readonly List<CheckResult> Collected = [];
    private static string currentArea = string.Empty;

    public static IReadOnlyList<CheckResult> Results => Collected;

    public static void BeginArea(string area)
    {
        currentArea = area;
    }

    public static void Check(string name, bool ok, string detail = "")
    {
        Collected.Add(new CheckResult(currentArea, name, ok, detail));
    }
}
