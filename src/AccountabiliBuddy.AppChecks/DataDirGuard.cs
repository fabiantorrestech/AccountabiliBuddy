namespace AccountabiliBuddy.AppChecks;

/// <summary>
/// Keeps every App-level check away from the owner's real data. <see cref="Enforce"/> is the runner's first statement, before any App code
/// runs: it creates a fresh folder under %TEMP% itself, points ACCOUNTABILIBUDDY_DATA_DIR at it and refuses to go on (exit code 3) unless
/// the variable then names exactly that folder, which must be new, empty and outside the app's real folders.
/// </summary>
/// <remarks>
/// How the app picks its data folder (App.axaml.cs, BuildServicesAndWindow): ACCOUNTABILIBUDDY_DATA_DIR wins in every build (Debug or
/// Release); without it, an installed app uses %LocalAppData%\AccountabiliBuddy and anything else the "-Dev" folder. TickDiag and
/// WinEventActivityWatcher read the same variable (falling back to "-Dev"). So with the variable pinned to the temp folder, no App code
/// path can reach the real folders. A value that was already set outside is never trusted: it is replaced by the folder made here.
/// Checks that build a LocalDatabase themselves take their folder from <see cref="NewFolder"/>, which is asserted to be inside it.
/// </remarks>
public static class DataDirGuard
{
    public const string Variable = "ACCOUNTABILIBUDDY_DATA_DIR";

    private static string? _directory;

    /// <summary>The temp data folder this run uses (set by <see cref="Enforce"/>).</summary>
    public static string Directory => _directory ?? throw new InvalidOperationException("DataDirGuard.Enforce was not called first.");

    /// <summary>Creates the fresh temp folder, points the variable at it and verifies it. Exits the process with code 3 on any doubt.</summary>
    public static string Enforce(string programName)
    {
        string chosen = Path.Combine(Path.GetTempPath(), "AccountabiliBuddy-checks", $"{programName}-{Guid.NewGuid():N}");
        string? problem = WhyUnsafe(chosen);
        if (problem is not null)
        {
            Refuse($"{Variable}='{chosen}': {problem}");
        }

        string full = Path.GetFullPath(chosen);
        if (System.IO.Directory.Exists(full))
        {
            Refuse($"the data folder '{full}' already exists; a run must start on a folder it creates itself.");
        }

        System.IO.Directory.CreateDirectory(full);
        Environment.SetEnvironmentVariable(Variable, full);
        if (!string.Equals(Environment.GetEnvironmentVariable(Variable), full, StringComparison.Ordinal))
        {
            Refuse($"{Variable} could not be set for this process.");
        }

        if (System.IO.Directory.EnumerateFileSystemEntries(full).Any())
        {
            Refuse($"the data folder '{full}' is not empty right after it was created.");
        }

        _directory = full;
        Console.WriteLine($"data folder (temp): {full}");
        return full;
    }

    /// <summary>A new empty folder inside this run's temp data folder, for checks that need several throwaway databases.</summary>
    public static string NewFolder(string name)
    {
        string folder = Path.Combine(Directory, $"{name}-{Guid.NewGuid():N}");
        AssertSafe(folder);
        System.IO.Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Throws when <paramref name="path"/> is not under %TEMP% or is one of the app's real data folders.</summary>
    public static void AssertSafe(string path)
    {
        string? problem = WhyUnsafe(path);
        if (problem is not null)
        {
            throw new InvalidOperationException($"Unsafe data path '{path}': {problem}");
        }
    }

    /// <summary>Deletes the run's temp data folder (after every database is closed); a leftover folder is harmless, so failures are ignored.</summary>
    public static void Cleanup()
    {
        if (_directory is null)
        {
            return;
        }

        try
        {
            AssertSafe(_directory);
            System.IO.Directory.Delete(_directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }

    private static void Refuse(string message)
    {
        Console.Error.WriteLine("REFUSED: " + message);
        Environment.Exit(3);
    }

    private static string? WhyUnsafe(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "not a valid path";
        }

        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (!full.StartsWith(temp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return $"not under %TEMP% ({temp})";
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string real in new[] { "AccountabiliBuddy", "AccountabiliBuddy-Dev", "AccountabiliBuddyApp" })
        {
            string realFull = Path.Combine(localAppData, real);
            if (full.Equals(realFull, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(realFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return $"inside the app's real folder {realFull}";
            }
        }

        return null;
    }
}
