using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskActionFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Undo of task actions, undo inside the session cap (with the view mirror and touch throttle checks of the same block), and undo of Bring back.
/// </summary>
internal static class TaskUndoChecks
{
    public static void Run()
    {
        Undo();
        UndoSessionCapViewMirrorAndTouch();
        UndoOfBringBack();
    }

    // Recovered checks, from "undo".
    private static void Undo()
    {
        var l0 = XLists();
        var r = TaskActions.Move(l0, [G(1), G(2)], TaskBin.Later, now, self);
        var x_l1 = XNorm(r.Lists, now);
        Check("undo/move: two tasks go to the end of Later, in order, keeping ids and numbers",
            XLive(x_l1, G(1))?.Bin == TaskBin.Later && XLive(x_l1, G(2))?.Bin == TaskBin.Later && XLive(x_l1, G(1))!.Position == 2 && XLive(x_l1, G(2))!.Position == 3
            && XLive(x_l1, G(2))!.Number!.Value == 11 && r.Toast == "2 tasks → Later");
        var e = TaskUndoRules.Capture(l0, r.Affected, TaskActionKind.Bulk, r.Toast);
        var x_l2 = XNorm(TaskUndoRules.Restore(x_l1, e, self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/move: restoring puts bins, positions, numbers and steps back exactly",
            XSame(XLive(x_l2, G(1)), XLive(l0, G(1))) && XSame(XLive(x_l2, G(2)), XLive(l0, G(2))) && XLive(x_l2, G(2))!.Steps!.Count == 3);
        Check("undo/move: moving into This session is refused by the pure rules (the cap decides, not this)", !TaskActions.Move(l0, [G(1)], TaskBin.Session, now, self).Changed);
        Check("undo/move: unfocus when a task leaves This session",
            XLive(TaskActions.Move(new TaskLists([XT(7, "With focus", TaskBin.Session, 1, 20, edit: t => t with { Steps = [new TaskStep(G(2007), "s", Focus: true)] })], [], [], []), [G(7)], TaskBin.Queued, now, self).Lists, G(7))!.Steps![0].Focus == false);

        // finish a Shelf task: it settles into History; undo brings it x_back
        var rf = TaskActions.Finish(l0, [G(1)], now, self);
        var lf = XNorm(rf.Lists, now);
        Check("undo/finish: a finished Shelf task settles into History as finished", XLive(lf, G(1)) is null && lf.Log.Any(i => i.Id == G(1) && i.Entry.IsLive && i.Entry.Kind == TaskHistoryKind.Finished));
        var lfu = XNorm(TaskUndoRules.Restore(lf, TaskUndoRules.Capture(l0, rf.Affected, TaskActionKind.Finish, rf.Toast), self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/finish: undone, the task is back open in its bin with its number and the History entry is gone",
            XSame(XLive(lfu, G(1)), XLive(l0, G(1))) && !lfu.Log.Any(i => i.Id == G(1) && i.Entry.IsLive));
        // finish a Queued task stays in Done bin; reopen goes x_back to PrevBin
        var rq = TaskActions.Finish(l0, [G(5)], now, self);
        Check("undo/finish: a Queued task finished sits in Finished today with its previous bin", XLive(rq.Lists, G(5))!.Bin == TaskBin.Done && XLive(rq.Lists, G(5))!.PrevBin == TaskBin.Queued && XLive(rq.Lists, G(5))!.DoneAt == now);
        var rr = TaskActions.Reopen(rq.Lists, [G(5)], now, self);
        Check("undo/finish: unticked, it goes back to Queued", XLive(rr.Lists, G(5))!.Bin == TaskBin.Queued && XLive(rr.Lists, G(5))!.DoneAt is null && rr.Toast == "Back in Queued");

        // delete + undo
        var rd = TaskActions.Delete(l0, [G(2)], now, self);
        var ld = XNorm(rd.Lists, now);
        var delEntry = ld.Log.FirstOrDefault(i => i.Id == G(2));
        Check("undo/delete: deleted, the task is a tombstone and History holds a deleted entry with everything it had",
            XLive(ld, G(2)) is null && delEntry is { Entry: { IsLive: true, Kind: TaskHistoryKind.Deleted } } && delEntry.Entry.Task.Title == "Beta task" && delEntry.Entry.Task.Steps!.Count == 3
            && rd.Toast == "Deleted “Beta task”");
        var ldu = XNorm(TaskUndoRules.Restore(ld, TaskUndoRules.Capture(l0, rd.Affected, TaskActionKind.Delete, rd.Toast), self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/delete: undone, the same task is back (id, number, steps, label, tags, note, place) and its entry is gone",
            XSame(XLive(ldu, G(2)), XLive(l0, G(2))) && !ldu.Log.Any(i => i.Id == G(2) && i.Entry.IsLive));
        Check("undo/delete: undo after a sync round trip still wins over the tombstone (it is stamped after it)",
            TaskListRules.MergeLists(ld, ldu, otherPc, now.AddMinutes(2)).Tasks.First(i => i.Id == G(2)).Task.IsLive);

        // edit + undo
        var re = TaskActions.Rename(l0, G(1), "Alpha renamed", now, self);
        var le = XNorm(re.Lists, now);
        var leu = XNorm(TaskUndoRules.Restore(le, TaskUndoRules.Capture(l0, re.Affected, TaskActionKind.Edit, re.Toast), self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/edit: rename then undo gives the old title back", XLive(le, G(1))!.Title == "Alpha renamed" && XLive(leu, G(1))!.Title == "Alpha task" && XSame(XLive(leu, G(1)), XLive(l0, G(1))));

        // bulk label + undo
        var rl = TaskActions.SetLabel(l0, [G(1), G(3), G(4)], xLabHome, now, self, null);
        var rlu = XNorm(TaskUndoRules.Restore(rl.Lists, TaskUndoRules.Capture(l0, rl.Affected, TaskActionKind.Bulk, rl.Toast), self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/bulk: label on three tasks, undone together", rl.Affected.Count == 3 && XLive(rl.Lists, G(3))!.LabelId == xLabHome && rl.Toast == "Label Home"
            && XSame(XLive(rlu, G(1)), XLive(l0, G(1))) && XSame(XLive(rlu, G(3)), XLive(l0, G(3))) && XSame(XLive(rlu, G(4)), XLive(l0, G(4))));

        // reorder + undo
        var ro = TaskActions.Reorder(l0, G(2), G(1), now, self);
        Check("undo/move: reorder puts a task before another", XLive(ro.Lists, G(2))!.Position < XLive(ro.Lists, G(1))!.Position);
        var rou = TaskUndoRules.Restore(ro.Lists, TaskUndoRules.Capture(l0, ro.Affected, TaskActionKind.Move, ro.Toast), self, now.AddMinutes(1));
        Check("undo/move: reorder undone puts the place back exactly", XLive(rou, G(2))!.Position == 2);

        // step tick finishes the task
        var one = new TaskLists([XT(8, "One step", TaskBin.Queued, 1, 30, edit: t => t with { Steps = [new TaskStep(G(2008), "only")] })], [], [], []);
        var rt = TaskActions.TickStep(one, G(8), G(2008), now, self);
        Check("undo/step: ticking the last step finishes the task with the all-done toast", XLive(rt.Lists, G(8))!.Bin == TaskBin.Done && rt.Toast == "All steps done · “One step” finished");
        var rtu = TaskUndoRules.Restore(rt.Lists, TaskUndoRules.Capture(one, rt.Affected, TaskActionKind.Finish, rt.Toast), self, now.AddMinutes(1));
        Check("undo/step: undone, the step is open again and the task is back in Queued", XLive(rtu, G(8))!.Bin == TaskBin.Queued && !XLive(rtu, G(8))!.Steps![0].IsDone);
        var rto = TaskActions.TickStep(rt.Lists, G(8), G(2008), now.AddMinutes(2), self);
        Check("undo/step: unticking a step of a finished task puts the task back where it was", XLive(rto.Lists, G(8))!.Bin == TaskBin.Queued && rto.Toast == "Step 30a reopened".Replace("30a", "30a"));
        var rs2 = TaskActions.TickStep(XLists(), G(2), G(2002), now, self);
        Check("undo/step: a step tick says which step (number and letter) and touches the task", rs2.Toast == "Step 11b done" && XLive(rs2.Lists, G(2))!.TouchedAt == now);
        var radd = TaskActions.AddStep(rt.Lists, G(8), "another", null, now.AddMinutes(3), self);
        Check("undo/step: adding a step to a finished task unticks it and puts it back", XLive(radd.Lists, G(8))!.Bin == TaskBin.Queued && XLive(radd.Lists, G(8))!.Steps!.Count == 2);

        // stack
        var stack = new TaskUndoStack();
        for (int i = 0; i < 12; i++) stack.Push(new TaskUndoEntry(TaskActionKind.Edit, "e" + i, new Dictionary<Guid, SyncTaskItem?>(), new Dictionary<Guid, SyncTaskLogItem?>()));
        stack.TryPop(out var newest);
        Check("undo/stack: it keeps the last 10 actions, newest first", stack.Count == 9 && newest!.Text == "e11" && TaskUndoStack.Capacity == 10);
        while (stack.TryPop(out var _)) { }
        Check("undo/stack: empty after popping everything", stack.Count == 0 && !stack.TryPop(out var _) && stack.Peek is null);

        // do again undo deletes the copy
        var hist = XNorm(TaskActions.Finish(XLists(), [G(1)], T(24 * 2), self).Lists, T(24 * 2));
        var rda = TaskHistoryRules.DoAgain(hist, G(1), now, self);
        var rdaN = XNorm(rda.Lists, now);
        Check("undo/do-again: undoing a do-again removes the copy",
            XLive(XNorm(TaskUndoRules.Restore(rdaN, TaskUndoRules.Capture(hist, rda.Affected, TaskActionKind.History, rda.Toast), self, now.AddMinutes(1)), now.AddMinutes(1)), rda.Affected[0]) is null);
    }

    // Recovered checks, from "M2.3 fix round: undo respects the session cap; views mirror once; touch throttle".
    private static void UndoSessionCapViewMirrorAndTouch()
    {
        var fl = new TaskLists(
        [
            XT(1, "left the session", TaskBin.Session, 1, 1, edit: t => t with { Steps = [new TaskStep(G(4001), "s1", Focus: true), new TaskStep(G(4002), "s2")] }),
            XT(2, "in checklist now", TaskBin.Session, 2, 2),
            XT(3, "shelf", TaskBin.Later, 1, 3),
        ], [], [], []);
        var fm = TaskActions.Move(fl, [G(1), G(2), G(3)], TaskBin.Later, now, self);
        var fe = TaskUndoRules.Capture(fl, fm.Affected, TaskActionKind.Bulk, fm.Toast);
        var (safe, sessionIds, _) = TaskUndoRules.ForRestore(fe, fm.Lists, id => id == G(2));
        Check("undo/cap: a task whose snapshot sat in This session is restored to Queued (unfocused) and handed to the session's own add",
            sessionIds.SequenceEqual([G(1)]) && safe.Tasks[G(1)]!.Task.Bin == TaskBin.Queued && safe.Tasks[G(1)]!.Task.Steps!.All(s => !s.Focus) && safe.Tasks[G(1)]!.Task.Number!.Value == 1);
        Check("undo/cap: nothing in the entry restores a Session bin, and a task now in the checklist is left out (never edited behind the session)",
            safe.Tasks.Values.All(v => v!.Task.Bin != TaskBin.Session) && !safe.Tasks.ContainsKey(G(2)) && safe.Tasks.ContainsKey(G(1)));
        var fr = TaskUndoRules.Restore(fm.Lists, safe, self, now.AddMinutes(1));
        Check("undo/cap: restoring it puts the task in Queued, with its id, number and steps; the skipped task stays where it is",
            XLive(fr, G(1)) is { Bin: TaskBin.Queued } q && q.Number!.Value == 1 && q.Steps!.Count == 2 && XLive(fr, G(2))!.Bin == TaskBin.Later);
        var (xplain, none, _) = TaskUndoRules.ForRestore(TaskUndoRules.Capture(fl, [G(3)], TaskActionKind.Edit, ""), fl, _ => false);
        Check("undo/cap: an entry with no Session snapshot is unchanged", none.Count == 0 && xplain.Tasks[G(3)]!.Task.Bin == TaskBin.Later);

        var tmv = new TaskLists([], [], TaskViewEdits.WithBuiltIns(TaskLists.Empty, now).Views, []);
        var (withMirror, mirrored1) = TaskViewEdits.Save(tmv, "Mirrored", null, TaskViewConfig.Everything, now);
        var viewIds = new HashSet<Guid>();
        var toAdd1 = TaskViewEdits.PresetsToMirror([G(70), G(71)], viewIds, tmv);
        var lists2 = TaskViewEdits.Upsert(tmv, G(70), "Old filter", TaskViewConfig.Everything, now);
        var lists3 = TaskViewEdits.Delete(lists2, G(70), now.AddMinutes(1));
        Check("mirror: a filter with no view and not mirrored is added; one that has a view, or had one deleted, is never added again",
            toAdd1.SequenceEqual([G(70), G(71)]) && TaskViewEdits.PresetsToMirror([G(70), G(71)], viewIds, lists2).SequenceEqual([G(71)])
            && TaskViewEdits.PresetsToMirror([G(70), G(71)], viewIds, lists3).SequenceEqual([G(71)]));
        Check("mirror: a filter already mirrored is not added even when its view is gone from the list", TaskViewEdits.PresetsToMirror([G(70)], new HashSet<Guid> { G(70) }, tmv).Count == 0);

        var tt = XLive(fl, G(3))!;
        Check("touch throttle: touched within the hour counts as recent, an hour or more ago does not",
            TaskUntouched.TouchedRecently(tt with { TouchedAt = now.AddMinutes(-59) }, now) && !TaskUntouched.TouchedRecently(tt with { TouchedAt = now.AddMinutes(-60) }, now)
            && !TaskUntouched.TouchedRecently(tt with { TouchedAt = now.AddDays(-30) }, now));
    }

    // Recovered checks, from "undo of Bring back: Recently deleted entries of skipped tasks stay out".
    private static void UndoOfBringBack()
    {
        var entries = new[] { (Id: G(1), Name: "a"), (Id: G(2), Name: "b"), (Id: G(1), Name: "a2") };
        var bbBack = TaskUndoRules.ToReinstate(entries, e => e.Id, [G(1)]);
        Check("undo/bring back: only entries of tasks the undo restored go back to Recently deleted (a skipped task is never offered twice)",
            bbBack.Count == 1 && bbBack[0].Id == G(2));
        Check("undo/bring back: nothing skipped -> every entry goes back", TaskUndoRules.ToReinstate(entries, e => e.Id, []).Count == 3);
    }
}
