using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sync;

/// <summary>
/// GS3b review fixes: the pure relay rules (quota, retention, the older-app gate) and the late joiner's rule, as Core checks and as parity
/// fixtures for the phone (area "gs3bfix": relay-quota, relay-keep, knows-history, late-prunable, all-accounted).
/// </summary>
internal static class RelayRulesChecks
{
    static readonly DateTimeOffset Now = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
    static readonly Guid A = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    static readonly Guid B = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    static readonly Guid C = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    static readonly Guid GoalOld = Guid.Parse("33333333-0000-0000-0000-0000000000b1");
    static readonly Guid GoalNew = Guid.Parse("33333333-0000-0000-0000-0000000000b2");

    static string T(DateTimeOffset t) => t.ToString("yyyy-MM-ddTHH:mm:ssK");

    static string M((int Year, int Month) m) => $"{m.Year:D4}-{m.Month:D2}";

    static GoalEntry Row(Guid goal, DateTimeOffset stamp) => new(Guid.NewGuid(), goal, DateOnly.FromDateTime(stamp.UtcDateTime), null, 1, GoalEntrySource.Hand, stamp);

    // ---- cases (shared by the checks and the fixture writer)
    static readonly (int Years, int Devices, int Expected)[] Quotas =
    [
        (0, 1, 48), (0, 3, 16), (0, 5, 9), (1, 3, 15), (10, 5, 7), (10, 3, 12), (47, 5, 0), (48, 2, 0), (60, 2, 0), (3, 0, 45), (-2, 1, 48),
    ];

    sealed record KeepCase(string Name, (int, int)[] Months, bool Roller, int Quota, (int, int)[] Expected);

    static IReadOnlyList<KeepCase> KeepCases() =>
    [
        new("roller keeps finished months newest first, at most the quota", [(2026, 3), (2027, 2), (2026, 12), (2027, 3), (2026, 11)], true, 3, [(2027, 3), (2027, 2), (2026, 12)]),
        new("roller with a big quota keeps them all (a month listed twice once)", [(2026, 3), (2027, 2), (2027, 2)], true, 10, [(2027, 2), (2026, 3)]),
        new("a device that is not the roller keeps open months only (this and the last month)", [(2026, 3), (2027, 2), (2026, 12), (2027, 3)], false, 10, [(2027, 3), (2027, 2)]),
        new("not the roller, quota 1: the newest open month", [(2027, 2), (2027, 3)], false, 1, [(2027, 3)]),
        new("quota 0 keeps nothing", [(2027, 3)], true, 0, []),
        new("in March, January and December are finished: not kept by a device that is not the roller", [(2026, 12), (2027, 1), (2026, 11)], false, 5, []),
    ];

    static readonly (string Kind, string? Version, bool Expected)[] Versions =
    [
        ("pc", "0.1.134", true), ("pc", "0.1.133", false), ("pc", "0.1.200", true), ("pc", "0.2.0", true), ("pc", "1.0.0", true), ("pc", "0.1.99", false),
        ("pc", "0.1.134-dev", true), ("pc", "0.1.134.7", true), ("pc", "", false), ("pc", null, false), ("pc", "abc", false),
        ("phone", "0.1.78", true), ("phone", "0.1.77", false), ("phone", "0.1.134", true), ("phone", "0.1.9", false),
        ("watch", "0.0.1", true), ("watch", null, true), ("tablet", "9.9.9", false), (null!, "9.9.9", false),
    ];

    sealed record LateCase(string Name, GoalEntry[] Dropped, DateTimeOffset? FirstDropAt, Guid[] Active, Guid Self, Dictionary<Guid, DateTimeOffset> Merges, Guid[] Already, Guid[] Expected);

    static IReadOnlyList<LateCase> LateCases()
    {
        DateTimeOffset after = Now.AddHours(-1);
        DateTimeOffset before = Now.AddDays(-3);
        DateTimeOffset firstDrop = Now.AddDays(-2);
        GoalEntry old1 = Row(GoalOld, Now.AddDays(-80));
        GoalEntry old2 = Row(GoalOld, Now.AddDays(-45));
        GoalEntry recent = Row(GoalNew, Now.AddDays(-4));
        GoalEntry borderline = Row(GoalNew, Now.AddDays(-30));
        return
        [
            new("every other active device merged after the first drop: a goal whose rows are all older than 30 days is freed", [old1, old2], firstDrop, [A, B, C], C,
                new() { [A] = after, [B] = after }, [], [GoalOld]),
            new("one active device has not merged since the first drop: nothing is freed", [old1], firstDrop, [A, B, C], C, new() { [A] = after, [B] = before }, [], []),
            new("an active device never merged: nothing is freed", [old1], firstDrop, [A, B, C], C, new() { [A] = after }, [], []),
            new("no first drop recorded: nothing is freed", [old1], null, [A, B, C], C, new() { [A] = after, [B] = after }, [], []),
            new("one recent row keeps the whole goal (it may still arrive)", [Row(GoalNew, Now.AddDays(-80)), recent], firstDrop, [A, C], C, new() { [A] = after }, [], []),
            new("a goal with rows exactly 30 days old is not freed (older than 30 days is the rule)", [borderline], firstDrop, [A, C], C, new() { [A] = after }, [], []),
            new("a merge exactly at the first drop is not after it", [old1], firstDrop, [A, C], C, new() { [A] = firstDrop }, [], []),
            new("a goal already pruned is not reported again; alone in the group nothing to wait for", [old1], firstDrop, [C], C, new(), [GoalOld], []),
            new("alone in the group: freed as soon as a drop was seen", [old1], firstDrop, [C], C, new(), [], [GoalOld]),
            new("two goals: only the old one is freed", [old1, recent], firstDrop, [A, C], C, new() { [A] = after }, [], [GoalOld]),
        ];
    }

    static (GoalHistoryListing[] Listing, Dictionary<GoalHistoryFileKey, DateTimeOffset> Read, HashSet<GoalHistoryFileKey> Skipped, bool Expected)[] AccountedCases()
    {
        GoalHistoryFileKey m1 = GoalHistoryFileKey.ForMonth(A, 2026, 5);
        GoalHistoryFileKey m2 = GoalHistoryFileKey.ForMonth(B, 2026, 6);
        GoalHistoryFileKey y = GoalHistoryFileKey.ForYear(2025, A);
        DateTimeOffset t1 = Now.AddDays(-5);
        DateTimeOffset t2 = Now.AddDays(-2);
        GoalHistoryListing[] listing = [new(m1, t1), new(m2, t2), new(y, t1)];
        return
        [
            (listing, new() { [m1] = t1, [m2] = t2, [y] = t1 }, [], true),
            (listing, new() { [m1] = t1, [m2] = t2 }, [], false),
            (listing, new() { [m1] = t1, [m2] = t2 }, [y], true),
            (listing, new() { [m1] = t1, [m2] = t1, [y] = t1 }, [], false),
            (listing, new() { [m1] = t1, [m2] = t2, [y] = t1 }, [m1], true),
            ([], new(), [], true),
        ];
    }

    public static void Run(Action<string, bool, string> check)
    {
        check("gs3bfix/quota: floor((64 - 16 - yearFiles) / devices), never below 0, at least one device counted",
            Quotas.All(item => GoalHistoryRules.RelayQuota(item.Years, item.Devices) == item.Expected), string.Join(",", Quotas.Select(item => GoalHistoryRules.RelayQuota(item.Years, item.Devices))));
        foreach (KeepCase item in KeepCases())
        {
            var got = GoalHistoryRules.RelayKeep(item.Months.Select(m => (m.Item1, m.Item2)), item.Roller, item.Quota, Now);
            check("gs3bfix/keep: " + item.Name, got.SequenceEqual(item.Expected.Select(m => (m.Item1, m.Item2))), string.Join(",", got.Select(M)));
        }

        check("gs3bfix/gate: only an app that knows history files (pc from 0.1.134, phone from 0.1.78, a watch always) passes; an unreadable version does not",
            Versions.All(item => GoalHistoryRules.KnowsHistory(item.Kind, item.Version) == item.Expected),
            string.Join(",", Versions.Where(item => GoalHistoryRules.KnowsHistory(item.Kind, item.Version) != item.Expected).Select(item => item.Kind + "/" + item.Version)));
        foreach (LateCase item in LateCases())
        {
            IReadOnlyList<Guid> got = GoalHistoryRules.LatePrunable(item.Dropped, item.FirstDropAt, item.Active.Select(id => new GoalHistoryDevice(id, true, null)), item.Self, item.Merges, item.Already.ToHashSet(), Now);
            check("gs3bfix/late-prunable: " + item.Name, got.SequenceEqual(item.Expected), string.Join(",", got));
        }

        int index = 0;
        foreach (var item in AccountedCases())
        {
            check($"gs3bfix/all-accounted #{++index}", GoalHistoryRules.AllAccountedFor(item.Listing, item.Read, item.Skipped) == item.Expected, "");
        }

        // Merge with the late joiner's rule: the file with only a long-gone goal's rows is recorded as read, one with a recent unknown goal's is not.
        var oldListing = new GoalHistoryListing(GoalHistoryFileKey.ForYear(2026, A), Now.AddDays(-20));
        var recentListing = new GoalHistoryListing(GoalHistoryFileKey.ForMonth(A, 2027, 2), Now.AddDays(-4));
        GoalHistoryRows[] files = [new(oldListing, [Row(GoalOld, Now.AddDays(-80))]), new(recentListing, [Row(GoalNew, Now.AddDays(-4))])];
        var late = new GoalHistoryLatePrune(Now.AddDays(-2), [new GoalHistoryDevice(A, true, null), new GoalHistoryDevice(C, true, null)], C, new Dictionary<Guid, DateTimeOffset> { [A] = Now.AddHours(-1) });
        GoalHistoryMerged withRule = GoalHistoryRules.Merge(GoalSyncLists.Empty, null, files, Now, new HashSet<Guid>(), late);
        GoalHistoryMerged without = GoalHistoryRules.Merge(GoalSyncLists.Empty, null, files, Now, new HashSet<Guid>(), null);
        check("gs3bfix/late-merge: with the rule the old goal's file is read and the goal reported as newly pruned; without it neither file is; the recent unknown goal's file never is",
            withRule.Read.Contains(oldListing) && !withRule.Read.Contains(recentListing) && withRule.NewlyPruned!.SequenceEqual([GoalOld]) && without.Read.Count == 0,
            $"read={withRule.Read.Count} pruned={withRule.NewlyPruned?.Count}");
    }

}
