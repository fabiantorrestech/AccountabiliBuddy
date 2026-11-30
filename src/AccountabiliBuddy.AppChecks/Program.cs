using AccountabiliBuddy.AppChecks;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.Checks.Shared;

// App checks on made-up data, in a throwaway data folder: no test framework, never the real data, no network. See Shared/AppCheckAreas.cs.
RunOptions? options = RunOptions.Parse(args, out string error);
if (options is null)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine(RunOptions.Usage);
    return 2;
}

// First, before any App code runs: the data folder is a fresh temp folder this run made itself (exits with code 3 otherwise).
DataDirGuard.Enforce("AppChecks");
try
{
    return new CheckRunner(AppCheckAreas.All, AppKnownFailures.All).Run(options);
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    DataDirGuard.Cleanup();
}
