using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The made-up old lists (next tasks, Later, come-backs, auto-saved, filters) most task checks start from, in a fixed zone and time, and the migration's results. Names are kept as the checks were written (lower case for what were locals).
/// </summary>
internal static class TaskFixtures
{
    public static string J<T>(T value) => JsonSerializer.Serialize(value, SyncJson.Options);

    public static readonly TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test-8", TimeSpan.FromHours(-8), "Test", "Test");
    public static readonly DateTimeOffset now = new(2026, 11, 11, 15, 0, 0, TimeSpan.FromHours(-8));
    public static DateTimeOffset T(double hoursAgo) => now.AddHours(-hoursAgo);
    public static readonly Guid self = Guid.Parse("11111111-0000-0000-0000-000000000001");
    public static readonly Guid otherPc = Guid.Parse("22222222-0000-0000-0000-000000000002");
    public static readonly Guid phone = Guid.Parse("33333333-0000-0000-0000-000000000003");
    public static Guid G(int n) => Guid.Parse($"aaaaaaaa-0000-0000-0000-{n:D12}");
    public static readonly PlannedSlot plan = PlannedSlot.At(new DateOnly(2026, 11, 12), G(900), new TimeOnly(9, 0));

    // ---------- Fixtures ----------
    public static readonly List<TaskCategory> categories = new List<TaskCategory>
    {
        new(G(1), "Work", "#2563EB", T(500)),
        new(G(2), "Home", "#16A34A"),
        new(G(3), "WORK", "#DC2626"),
    };
    public static readonly List<SessionSubtask> steps3 = new List<SessionSubtask> { new(G(101), "a step", T(30)), new(G(102), "b step", null), new(G(103), "c step", null) };
    public static readonly List<SyncNextTask> nextTasks = new List<SyncNextTask>
    {
        new(G(10), "N1 with steps", null, "Work", "#2563EB", steps3, T(20), null, 1, 25, "secret note", plan, ["proj", "Proj", "x"]),
        new(G(11), "N2 plain", null, null, null, null, T(19), null, 2),
        new(G(12), "N3 plain", null, "Home", "#16A34A", null, T(18), null, 3),
        new(G(13), "N4 done today", T(2), null, null, null, T(2), null, 4),
        new(G(14), "N5 done days ago", T(72), null, null, null, T(72), null, 5),
        new(G(15), "", null, null, null, null, T(10), T(10), 6),
        new(G(16), "", null, null, null, null, T(9), T(9), 7, LocalTo: otherPc),
        new(G(17), "N8 errands", null, "Errands", "#CA8A04", null, T(17), null, 8),
    };
    public static readonly List<SyncLaterItem> later = new List<SyncLaterItem>
    {
        new(G(20), "L1 due", [new SessionSubtask(G(201), "l step", null)], "Home", "#16A34A", 50, "later note", new DateOnly(2026, 11, 20), T(40), null, 1),
        new(G(21), "L2 ticked", null, null, null, null, null, null, T(240), null, 2, DoneAt: T(240)),
        new(G(22), "L3 next", null, null, null, null, null, null, T(41), null, 3, Bin: SyncLaterItem.NextBin),
        new(G(23), "L4 local here", null, null, null, null, null, null, T(42), null, 4, LocalTo: self),
    };
    public static readonly List<SyncParked> comebacks = new List<SyncParked>
    {
        new(G(30), "C1 open", T(100), null, T(100), null, 1),
        new(G(31), "C2 ticked", T(101), T(50), T(50), null, 2),
        new(G(32), "", T(102), null, T(60), T(60), 3),
    };
    public static readonly List<SyncAutoSavedItem> autoSaved = new List<SyncAutoSavedItem>
    {
        new(G(40), "A1 fresh", new DateOnly(2026, 11, 5), T(140), T(140), null, 1, Labels: ["auto"]),
        new(G(41), "A2 expired", new DateOnly(2026, 9, 30), T(24 * 40), T(24 * 40), null, 2),
    };
    public static readonly List<LegacyTaskFilter> presets = new List<LegacyTaskFilter>
    {
        new(G(50), "My preset", ["Later", "Unfinished"], [G(1)], false, "Today", "Oldest", "abc"),
    };
    public static readonly LegacyTaskFilter current = new LegacyTaskFilter(G(51), "", [], [], true, "Overdue", "MostRecent", "");

    public static TaskMigrationInput Input(bool numbering) => new(categories, nextTasks, later, comebacks, autoSaved, presets, current, now, zone, numbering);

    // MIG1: the migration now puts every open task in To sort. The later sections test the writer, reader, merge and store rules on a list
    // with tasks in every bin, so they run on this list: the migration's result re-binned the way it was before MIG1 (their rules don't depend on how a list arose).
    public static TaskMigrationResult Legacy(TaskMigrationResult r)
    {
        var nextById = nextTasks.ToDictionary(t => t.Id);
        var laterById = later.ToDictionary(t => t.Id);
        var positions = comebacks.ToDictionary(t => t.Id, t => t.Position).Concat(autoSaved.ToDictionary(t => t.Id, t => t.Position)).ToDictionary(p => p.Key, p => p.Value);
        var live = r.Tasks.Select(i => i.Task).ToList();
        var filled = TaskMigration.FillSession(
            live.Where(t => t.IsLive && t.DoneAt is null && nextById.ContainsKey(t.Id) && t.Bin == TaskBin.Sort).Select(t => t with { Position = nextById[t.Id].Position, Origin = null }),
            3).ToDictionary(t => t.Id);
        List<SyncTaskItem> items = r.Tasks.Select(i =>
        {
            TaskItem t = i.Task;
            if (t.IsLive && t.DoneAt is null && t.Bin == TaskBin.Sort)
            {
                if (filled.TryGetValue(t.Id, out TaskItem? f)) { t = t with { Bin = f.Bin, Position = f.Position, Steps = f.Steps, Origin = null }; }
                else if (laterById.TryGetValue(t.Id, out SyncLaterItem? l)) { t = t with { Bin = l.Bin == SyncLaterItem.NextBin ? TaskBin.Next : TaskBin.Later, Position = l.Position, Origin = null }; }
                else if (positions.TryGetValue(t.Id, out double pos)) { t = t with { Position = pos }; }
            }

            // The tests after the migration check run on a list as it was before MIG1: edited when the user last edited it (the migration's own time came later).
            DateTimeOffset edited = nextById.TryGetValue(t.Id, out SyncNextTask? ne) ? ne.EditedAt : laterById.TryGetValue(t.Id, out SyncLaterItem? le) ? le.EditedAt
                : comebacks.FirstOrDefault(c => c.Id == t.Id)?.EditedAt ?? autoSaved.FirstOrDefault(a => a.Id == t.Id)?.EditedAt ?? t.EditedAt;
            return t.IsLive ? new SyncTaskItem(t with { EditedAt = edited }, TaskFieldStamps.AllAt(new TaskFieldStamp(edited, Guid.Empty))) : i with { Task = t };
        }).OrderBy(i => i.Task.Bin).ThenBy(i => i.Position).ThenBy(i => i.Id.ToString("D"), StringComparer.Ordinal).ToList();
        return new TaskMigrationResult(items, r.Labels, r.Views, r.History, r.ViewSearches, r.Counts);
    }

    public static readonly TaskMigrationResult mNew = TaskMigration.Run(Input(true));
    public static readonly TaskMigrationResult m = Legacy(mNew);
    public static readonly TaskMigrationResult mOther = Legacy(TaskMigration.Run(Input(false)));
}
