namespace AccountabiliBuddy.Checks.Shared;

/// <summary>A named group of checks the runner can pick with <c>--area</c>.</summary>
internal sealed record CheckArea(string Name, Action Run)
{
    /// <summary>"tasks" picks every "tasks-..." area; a full name picks just that one.</summary>
    public bool Matches(string filter)
    {
        return Name.Equals(filter, StringComparison.OrdinalIgnoreCase)
            || Name.StartsWith(filter + "-", StringComparison.OrdinalIgnoreCase);
    }
}
