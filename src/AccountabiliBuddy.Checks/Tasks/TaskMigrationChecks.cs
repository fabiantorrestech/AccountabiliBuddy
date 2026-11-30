using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The task migration (old lists to one task list): counts, bins, history, tombstones, fields kept, and the same result every run.
/// </summary>
internal static class TaskMigrationChecks
{
    public static void Run()
    {
        Migration();
        Idempotency();
    }

    // Recovered checks, from "1. Migration".
    private static void Migration()
    {

        var c = mNew.Counts;
        TaskItem? Task(Guid id) => mNew.Tasks.Select(i => i.Task).FirstOrDefault(t => t.Id == id);
        Check("migration: counts balanced (sources == bins + history + expired + duplicates)", c.IsBalanced,
            $"sources {c.Sources.Values.Sum()} bins {c.Bins.Values.Sum()} history {c.History} expired {c.Expired} dup {c.Duplicates}");
        Check("migration: per-source counts", c.Sources["nextTasks"] == 6 && c.Sources["later"] == 4 && c.Sources["comebacks"] == 2 && c.Sources["autoSaved"] == 2
            && c.SourceTombstones["nextTasks"] == 2 && c.SourceTombstones["comebacks"] == 1, J(c.Sources) + J(c.SourceTombstones));
        Check("migration: bins (MIG1: every open task in To sort: N1 N2 N3 N8, L1 L3 L4, C1, A1; N4 in Finished)",
            c.Bins[TaskBin.Sort] == 9 && c.Bins[TaskBin.Done] == 1 && c.Bins[TaskBin.Session] == 0 && c.Bins[TaskBin.Queued] == 0
            && c.Bins[TaskBin.Later] == 0 && c.Bins[TaskBin.Next] == 0, J(c.Bins));
        Check("migration: history (N5, L2, C2 finished) and expired A2", c.History == 3 && c.Expired == 1
            && m.History.All(h => h.Entry.Kind == TaskHistoryKind.Finished && h.Entry.Task.DoneAt is not null));
        Check("migration: tombstones (N6, N7 stub, C3, + 3 moved to history)", c.Tombstones == 6 && Task(G(16))!.Devices?.Single() == otherPc && !Task(G(16))!.IsLive);
        TaskItem n1 = Task(G(10))!;
        Check("migration: N1 fields kept", n1.Bin == TaskBin.Sort && n1.Origin == TaskOrigins.EarlierVersion && n1.Title == "N1 with steps" && n1.Note == "secret note" && n1.EstimateMinutes == 25
            && n1.PlannedFor == plan && n1.LabelId == TaskLabel.IdFor("work") && n1.Tags!.SequenceEqual(["proj", "x"])
            && n1.Steps!.Count == 3 && n1.Steps[0].DoneAt is not null && n1.Steps.All(step => !step.Focus), J(n1));
        Check("migration: next-session tasks N2, N3, N8 in To sort with the earlier-version note", new[] { 11, 12, 17 }.All(n => Task(G(n))!.Bin == TaskBin.Sort && Task(G(n))!.Origin == TaskOrigins.EarlierVersion));
        Check("migration: To sort keeps the lists' order (next session, Later, come-backs, auto-saved), each in its own order, positions 1..n",
            mNew.Tasks.Where(i => i.Task.IsLive && i.Task.Bin == TaskBin.Sort).OrderBy(i => i.Position).Select(i => i.Task.Id)
                .SequenceEqual(new[] { 10, 11, 12, 17, 20, 22, 23, 30, 40 }.Select(G)) && mNew.Tasks.Where(i => i.Task.IsLive && i.Task.Bin == TaskBin.Sort).Select(i => i.Position).OrderBy(p => p).SequenceEqual(Enumerable.Range(1, 9).Select(n => (double)n)));
        Check("migration: no open task outside To sort and Finished", mNew.Tasks.Where(i => i.Task.IsLive).All(i => i.Task.Bin is TaskBin.Sort or TaskBin.Done));
        Check("migration: N4 done today -> Finished with prevBin", Task(G(13))!.Bin == TaskBin.Done && Task(G(13))!.PrevBin == TaskBin.Queued);
        TaskItem l1 = Task(G(20))!;
        Check("migration: L1 in To sort with due, steps, note, estimate, label", l1.Bin == TaskBin.Sort && l1.Origin == TaskOrigins.EarlierVersion && l1.DueOn == new DateOnly(2026, 11, 20) && l1.Steps!.Count == 1
            && l1.Note == "later note" && l1.EstimateMinutes == 50 && l1.LabelId == TaskLabel.IdFor("Home"));
        Check("migration: L3 (Next marker) in To sort; L4 local -> devices [self]", Task(G(22))!.Bin == TaskBin.Sort && Task(G(23))!.Bin == TaskBin.Sort && Task(G(23))!.Devices!.Single() == self);
        Check("migration: come-back origin Parked, auto-saved origin and tags", Task(G(30))!.Origin!.StartsWith("Parked ") && Task(G(30))!.Bin == TaskBin.Sort
            && Task(G(40))!.Origin == "Auto-saved Thu 11/5" && Task(G(40))!.Tags!.Single() == "auto", Task(G(30))!.Origin + " | " + Task(G(40))!.Origin);
        var labels = m.Labels.Select(l => l.Label).ToList();
        Check("migration: labels (Work, Home, Errands from item; WORK merged)", labels.Count == 3 && c.Labels == 2 && c.LabelsFromItems == 1
            && labels.Any(l => l.Name == "Errands" && l.Color == "#CA8A04") && labels.Single(l => l.Name == "Work").Color == "#2563EB");
        var liveNumbers = m.Tasks.Where(i => i.Task.IsLive).Select(i => i.Task.Number!).Concat(m.History.Select(h => h.Entry.Task.Number!)).ToList();
        Check("migration: every live task and history snapshot numbered, final, unique", liveNumbers.All(n => !n.Temporary) && liveNumbers.Select(n => n.Value).Distinct().Count() == liveNumbers.Count);
        TaskView pv = m.Views.Single(v => v.Id == G(50)).View;
        TaskView dv = m.Views.Single(v => v.Id == TaskView.DefaultId).View;
        Check("migration: views (3 built-ins + preset; search stays local)", m.Views.Count == 4 && pv.Config.Bins!.SequenceEqual([TaskBin.Next, TaskBin.Later])
            && pv.Config.Labels!.Single() == TaskLabel.IdFor("work") && pv.Config.Only.Due!.Single() == "today" && pv.Config.Sort == "oldest"
            && m.ViewSearches[G(50)] == "abc" && c.UnmappedStatuses == 1 && dv.Config.Sort == "newest" && dv.Config.NoLabel && !J(m.Views).Contains("abc"));
        // No field lost: every old item with text has its title somewhere.
        var allTitles = m.Tasks.Select(i => i.Task.Title).Concat(m.History.Select(h => h.Entry.Task.Title)).ToHashSet();
        var oldTitles = nextTasks.Where(t => t.DeletedAt is null).Select(t => t.Title).Concat(later.Select(t => t.Title)).Concat(comebacks.Where(t => t.DeletedAt is null).Select(t => t.Text)).Append("A1 fresh");
        Check("migration: no item lost (every titled old item present)", oldTitles.All(allTitles.Contains));

    }

    // Recovered checks, from "2. Idempotency".
    private static void Idempotency()
    {
        TaskMigrationResult m2 = Legacy(TaskMigration.Run(Input(true)));
        Check("idempotency: same input gives identical output", J(mNew) == J(TaskMigration.Run(Input(true))) && J(m) == J(m2));
        List<SyncTaskItem> twice = TaskFieldMerge.Merge(m.Tasks, m2.Tasks, now);
        List<SyncTaskItem> once = TaskFieldMerge.Merge(m.Tasks, [], now);
        Check("idempotency: merging two runs adds nothing", twice.Count == m.Tasks.Count && J(twice) == J(once));
        List<SyncTaskItem> mixed = TaskFieldMerge.Merge(m.Tasks, mOther.Tasks, now);
        Check("idempotency: a second PC's run (temporary numbers) merges without duplicates, finals win",
            mixed.Count == m.Tasks.Count && mixed.Where(i => i.Task.IsLive).All(i => i.Task.Number is { Temporary: false }));

    }
}
