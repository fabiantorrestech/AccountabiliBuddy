namespace AccountabiliBuddy.Checks.Shared;

/// <summary>One check's outcome: the area it ran in, its name, whether it held, and what to show when it didn't.</summary>
internal sealed record CheckResult(string Area, string Name, bool Ok, string Detail)
{
    public string FullName => Area + "/" + Name;
}
