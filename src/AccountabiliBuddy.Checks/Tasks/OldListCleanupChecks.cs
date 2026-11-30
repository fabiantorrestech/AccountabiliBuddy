using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskStoreFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskActionFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Old-list cleanups: duplicates across old lists, temporary numbers, undoing moves, ticked Later items, late deletes.
/// </summary>
internal static class OldListCleanupChecks
{
    public static void Run()
    {
        OldListCleanups();
    }

    // Recovered checks, from "Cleanup 12".
    private static void OldListCleanups()
    {
        // 2. the same id live in two old lists: the losing copy's title and note stay on the winner as conflicts
        var dupNext = new SyncNextTask(G(500), "dup winner", null, null, null, null, T(1), null, 1, Note: "winner note");
        var dupLater = new SyncLaterItem(G(500), "dup loser", null, null, null, null, "loser note", null, T(5), null, 1);
        var dupSame = new SyncLaterItem(G(501), "same", null, null, null, null, null, null, T(5), null, 2);
        var dupSameNext = new SyncNextTask(G(501), "same", null, null, null, null, T(1), null, 2);
        var dm = TaskMigration.Run(Input(true) with { NextTasks = [dupNext, dupSameNext], Later = [dupLater, dupSame], Comebacks = [], AutoSaved = [] });
        var dw = dm.Tasks.First(i => i.Id == G(500)).Task;
        var dsame = dm.Tasks.First(i => i.Id == G(501)).Task;
        Check("cleanup 2: the losing duplicate's differing title and note are kept as conflicts on the winner",
            dw.Title == "dup winner" && dw.Conflicts is { Count: 2 } && dw.Conflicts.Any(c => c.Field == TaskConflict.TitleField && c.OtherValue == "dup loser")
            && dw.Conflicts.Any(c => c.Field == TaskConflict.NoteField && c.OtherValue == "loser note"));
        Check("cleanup 2: identical duplicates make no conflict", dsame.Conflicts is null);

        // 4. a kept temporary number can't equal another task's former number
        TaskItem NT(int n, int number, bool temp, IReadOnlyList<int>? former = null) =>
            new(G(n), "t" + n, TaskBin.Sort, n, T(100 - n), T(1), T(1), new TaskNumber(number, temp), FormerNumbers: former);
        var numA = new SyncTaskItem(NT(510, 5, true), TaskFieldStamps.None);
        var numB = new SyncTaskItem(NT(511, 9, false, [5]), TaskFieldStamps.None);
        var numbered = TaskNumbering.AssignFinal([numA, numB], self, self, now);
        var c12_nA = numbered.First(i => i.Id == G(510)).Task;
        Check("cleanup 4: a temporary 5 is not kept when another task's former numbers hold 5",
            c12_nA.Number is { Temporary: false } na && na.Value != 5 && c12_nA.FormerNumbers!.Contains(5));
        var numC = new SyncTaskItem(NT(512, 5, true), TaskFieldStamps.None);
        Check("cleanup 4: with no clash a temporary number is still kept",
            TaskNumbering.AssignFinal([numC], self, self, now).First().Task.Number is { Value: 5, Temporary: false });

        // 8. undo and tidy-up put back only what the action changed
        var u0 = new TaskLists([XT(1, "Alpha", TaskBin.Sort, 1, 10), XT(2, "Beta", TaskBin.Sort, 2, 11)], [], [], []);
        var ur = TaskActions.Move(u0, [G(1)], TaskBin.Later, now, self);
        var ue = TaskUndoRules.Capture(u0, ur.Affected, TaskActionKind.Move, ur.Toast, ur.Lists);
        var edited = ur.Lists.Tasks.Select(i => i.Id == G(1) ? TaskEdits.Edit(i, TaskField.Title, i.Task with { Title = "Alpha edited elsewhere" }, now.AddMinutes(1), phone) : i).ToList();
        var ub = TaskUndoRules.Restore(new TaskLists(edited, [], [], []), ue, self, now.AddMinutes(2));
        Check("cleanup 8: undoing a move puts the bin back and keeps another device's later title edit",
            ue.Fields is { } uf && uf.Contains(TaskField.Bin) && !uf.Contains(TaskField.Title)
            && XLive(ub, G(1)) is { Bin: TaskBin.Sort, Title: "Alpha edited elsewhere" });
        var tl8 = new TaskLists([XT(3, "Gamma", TaskBin.Sort, 1, 12, touchedHoursAgo: 24 * 30)], [], [], []);
        var c12_tp = TaskTidyUp.Start(tl8, 3, now, new DateOnly(2026, 11, 11))!;
        var c12_moved = TaskTidyUp.Apply(tl8, c12_tp.Items[0], TidyUpChoice.MoveToNext, now, self).Lists;
        var movedEdited = new TaskLists(c12_moved.Tasks.Select(i => i.Id == G(3) ? TaskEdits.Edit(i, TaskField.Title, i.Task with { Title = "Gamma edited elsewhere" }, now.AddMinutes(1), phone) : i).ToList(), [], [], []);
        var rechosen = TaskTidyUp.Apply(movedEdited, c12_tp.Items[0], TidyUpChoice.Keep, now.AddMinutes(2), self).Lists;
        Check("cleanup 8: changing a tidy-up choice puts the bin back and keeps another device's title edit",
            XLive(rechosen, G(3)) is { Bin: TaskBin.Sort, Title: "Gamma edited elsewhere" });

        // 9. a ticked Later item shows as Finished in History, not Deleted
        var tick = later[0] with { DoneAt = now, EditedAt = now };
        var tickedLists = Local(L0, OldTaskFields.Empty with { Later = [tick] }, now);
        Check("cleanup 9: a ticked Later item is a Finished History entry and no Deleted one",
            tickedLists.Log.Any(i => i.Entry.IsLive && i.Entry.Task.Id == G(20) && i.Entry.Kind == TaskHistoryKind.Finished)
            && !tickedLists.Log.Any(i => i.Entry.IsLive && i.Entry.Task.Id == G(20) && i.Entry.Kind == TaskHistoryKind.Deleted));
        var tickedGone = Local(tickedLists, OldTaskFields.Empty with { Later = [tick with { DeletedAt = now.AddMinutes(1), EditedAt = now.AddMinutes(1) }] }, now.AddMinutes(1));
        Check("cleanup 9: deleting that ticked item afterwards files no Deleted entry",
            !tickedGone.Log.Any(i => i.Entry.IsLive && i.Entry.Task.Id == G(20) && i.Entry.Kind == TaskHistoryKind.Deleted));

        // 12. a stale delete (task c12_moved on another device after the delete was made) is reported; a move's own departure is not
        var s12 = new TaskLists([XT(7, "Moved task", TaskBin.Later, 1, 20)], [], [], []);
        var staleDel = new SyncLaterItem(G(7), "", null, null, null, null, null, null, T(10), T(10), 1);
        var s12edit = s12.Tasks[0];
        var s12moved = new[] { TaskEdits.Edit(s12edit, TaskField.Bin, s12edit.Task with { Bin = TaskBin.Queued }, now, phone) };
        Check("cleanup 12: a delete older than the task's move is reported with a toast text",
            TaskListRules.StaleDeletes(OldTaskFields.Empty with { Later = [staleDel] }, s12moved, now) is { Count: 1 } sl
            && TaskToasts.MovedElsewhere(sl[0]) == "“Moved task” was moved on another device, so it wasn't deleted");
        Check("cleanup 12: a delete made at the same moment as the move is not reported",
            TaskListRules.StaleDeletes(OldTaskFields.Empty with { Later = [staleDel with { DeletedAt = now, EditedAt = now }] }, s12moved, now).Count == 0);
    }
}
