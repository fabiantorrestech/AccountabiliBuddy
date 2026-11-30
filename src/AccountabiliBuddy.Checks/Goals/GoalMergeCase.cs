using AccountabiliBuddy.Core.Goals;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>One GS1a merge case: two devices' goal parts (as sync-file JSON), the receiver's now, and what must hold of the result.</summary>
internal sealed record GoalMergeCase(string Name, string First, string Second, DateTimeOffset Now, Func<GoalSyncLists, bool> Holds);
