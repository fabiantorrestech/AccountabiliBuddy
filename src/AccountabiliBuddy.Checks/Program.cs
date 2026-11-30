using AccountabiliBuddy.Checks.Shared;

// Core checks on made-up data: no test framework, no files, no network. See Shared/CheckAreas.cs for what runs.
RunOptions? options = RunOptions.Parse(args, out string error);
if (options is null)
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine(RunOptions.Usage);
    return 2;
}

return new CheckRunner(CheckAreas.All, KnownFailures.All).Run(options);
