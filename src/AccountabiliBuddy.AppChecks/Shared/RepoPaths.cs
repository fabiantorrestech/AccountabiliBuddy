namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// Where the repo is, for the checks that read the App's own source text (a check that scans every HttpClient user, or the wiring of a
/// service in App.axaml.cs). Found by walking up from the build folder to the folder that holds AccountabiliBuddy.sln.
/// </summary>
internal static class RepoPaths
{
    /// <summary>The repo's root folder, with forward slashes and no trailing slash.</summary>
    public static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "AccountabiliBuddy.sln")))
        {
            folder = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar));
        }

        return (folder ?? throw new InvalidOperationException("AccountabiliBuddy.sln not found above " + AppContext.BaseDirectory)).Replace('\\', '/').TrimEnd('/');
    }
}
