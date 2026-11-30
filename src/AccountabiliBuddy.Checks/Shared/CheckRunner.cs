namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// Runs the picked areas in order, prints one line per check (<c>PASS area/name</c>, <c>FAIL area/name -- detail</c>, <c>KNOWN ...</c> for a
/// listed real bug), the count per area and the total, and writes the same lines to the results file when asked. Exit code 1 on any FAIL.
/// </summary>
internal sealed class CheckRunner(IReadOnlyList<CheckArea> areas, IReadOnlyDictionary<string, string> knownFailures)
{
    public int Run(RunOptions options)
    {
        if (options.ListAreas)
        {
            foreach (CheckArea area in areas)
            {
                Console.WriteLine(area.Name);
            }

            return 0;
        }

        List<CheckArea> picked = areas.Where(area => options.Areas.Count == 0 || options.Areas.Any(area.Matches)).ToList();
        if (picked.Count == 0)
        {
            Console.Error.WriteLine("no area matches: " + string.Join(", ", options.Areas) + " (see --list-areas)");
            return 2;
        }

        foreach (CheckArea area in picked)
        {
            RunArea(area);
        }

        List<string> lines = Report(CheckLog.Results, picked, out int failed);
        foreach (string line in lines)
        {
            Console.WriteLine(line);
        }

        if (options.ResultsFile is { } path)
        {
            File.WriteAllLines(path, lines);
        }

        return failed == 0 ? 0 : 1;
    }

    private static void RunArea(CheckArea area)
    {
        CheckLog.BeginArea(area.Name);
        try
        {
            area.Run();
        }
        catch (Exception ex)
        {
            CheckLog.Check("ran without throwing", false, ex.GetType().Name + ": " + ex.Message + " " + ex.StackTrace);
        }
    }

    private List<string> Report(IReadOnlyList<CheckResult> results, IReadOnlyList<CheckArea> picked, out int failed)
    {
        var lines = new List<string>();
        int passed = 0, known = 0;
        failed = 0;

        foreach (CheckResult result in results)
        {
            bool isKnown = knownFailures.TryGetValue(result.FullName, out string? reason);
            if (result.Ok)
            {
                passed++;
                lines.Add("PASS " + result.FullName + (isKnown ? "  (listed in KnownFailures: it passes now, take it off the list)" : string.Empty));
            }
            else if (isKnown)
            {
                known++;
                lines.Add("KNOWN " + result.FullName + "  -- " + reason + (result.Detail.Length == 0 ? string.Empty : "  -- " + result.Detail));
            }
            else
            {
                failed++;
                lines.Add("FAIL " + result.FullName + (result.Detail.Length == 0 ? string.Empty : "  -- " + result.Detail));
            }
        }

        foreach (string area in picked.Select(area => area.Name).Distinct())
        {
            List<CheckResult> inArea = results.Where(result => result.Area == area).ToList();
            lines.Add($"AREA {area}: {inArea.Count(result => result.Ok)}/{inArea.Count} passed");
        }

        lines.Add($"TOTAL {passed}/{results.Count} passed, {failed} failed, {known} known failures");
        return lines;
    }
}
