using AccountabiliBuddy.Core.Goals;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>GS3a: Q649's pure rule (orchestrator, proposal 1): a pruned goal's rows never keep a history file unread.</summary>
internal static class GoalHistoryPruneChecks
{
    public static void Run(Action<string, bool, string> check)
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        Guid device = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
        Guid prunedGoal = Guid.Parse("22222222-0000-0000-0000-0000000000a9");
        Guid comingGoal = Guid.Parse("22222222-0000-0000-0000-0000000000a8");
        var tombstone = new Goal(prunedGoal, Guid.Empty, string.Empty, string.Empty, string.Empty, GoalKind.Habit, GoalTombstones.PlaceholderTarget, [],
            now.AddDays(-80), 1, now.AddDays(-40), DeletedAt: now.AddDays(-40));
        GoalSyncLists before = GoalSyncLists.Empty with { Goals = [tombstone] };
        GoalSyncLists after = GoalSyncMerge.Merge(before, GoalSyncLists.Empty, now);
        IReadOnlyList<Guid> pruned = GoalHistoryRules.PrunedGoalIds(before, after);
        check("gs3a/q649: a goal tombstone the merge pruned (30 days) is reported once as a pruned goal id",
            after.Goals.Count == 0 && pruned.SequenceEqual([prunedGoal]) && GoalHistoryRules.PrunedGoalIds(after, after).Count == 0, string.Join(",", pruned));

        var listing = new GoalHistoryListing(GoalHistoryFileKey.ForMonth(device, 2026, 9), now.AddDays(-60));
        var otherListing = new GoalHistoryListing(GoalHistoryFileKey.ForMonth(device, 2026, 10), now.AddDays(-50));
        var prunedRow = new GoalEntry(Guid.NewGuid(), prunedGoal, new DateOnly(2026, 9, 3), null, 1, GoalEntrySource.Hand, now.AddDays(-100));
        var comingRow = new GoalEntry(Guid.NewGuid(), comingGoal, new DateOnly(2026, 10, 3), null, 1, GoalEntrySource.Hand, now.AddDays(-90));
        GoalHistoryRows[] files = [new(listing, [prunedRow]), new(otherListing, [comingRow])];
        GoalHistoryMerged plain = GoalHistoryRules.Merge(after, null, files, now);
        GoalHistoryMerged withSet = GoalHistoryRules.Merge(after, null, files, now, new HashSet<Guid>(pruned));
        check("gs3a/q649: a file whose only dropped rows belong to a pruned goal is recorded as read; one with a row of a goal that may still arrive is not",
            !plain.Read.Contains(listing) && withSet.Read.Contains(listing) && !withSet.Read.Contains(otherListing)
            && withSet.Dropped.Count == 2 && withSet.Lists.Entries.Count == 0,
            $"read={withSet.Read.Count} dropped={withSet.Dropped.Count}");
    }
}
