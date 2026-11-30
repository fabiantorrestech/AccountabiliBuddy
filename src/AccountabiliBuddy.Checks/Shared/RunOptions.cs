namespace AccountabiliBuddy.Checks.Shared;

/// <summary>The runner's switches: <c>--area &lt;name&gt;</c> (repeatable), <c>--list-results &lt;file&gt;</c>, <c>--list-areas</c>.</summary>
internal sealed record RunOptions(IReadOnlyList<string> Areas, string? ResultsFile, bool ListAreas)
{
    public const string Usage = "usage: AccountabiliBuddy.Checks [--area <name>]... [--list-results <file>] [--list-areas]";

    /// <summary>The options, or null with <paramref name="error"/> set when the arguments can't be read.</summary>
    public static RunOptions? Parse(IReadOnlyList<string> args, out string error)
    {
        var areas = new List<string>();
        string? resultsFile = null;
        bool listAreas = false;
        error = string.Empty;

        for (int i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--area" when i + 1 < args.Count:
                    areas.Add(args[++i]);
                    break;
                case "--list-results" when i + 1 < args.Count:
                    resultsFile = args[++i];
                    break;
                case "--list-areas":
                    listAreas = true;
                    break;
                default:
                    error = "unknown or incomplete argument: " + args[i];
                    return null;
            }
        }

        return new RunOptions(areas, resultsFile, listAreas);
    }
}
