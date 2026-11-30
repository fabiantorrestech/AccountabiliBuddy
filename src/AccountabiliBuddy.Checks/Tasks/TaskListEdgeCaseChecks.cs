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
/// Task list edge cases: a QR file never carries the task list, undo since, breaks and focus.
/// </summary>
internal static class TaskListEdgeCaseChecks
{
    public static void Run()
    {
        EdgeCases();
    }

    // Recovered checks, from "M1-M2 milestone review fixes".
    private static void EdgeCases()
    {
        // 1. a QR file never carries the task list
        var qcard = new SyncDeviceCard(self, "PC", "pc", "1", now, [], false, new Dictionary<Guid, DateTimeOffset>());
        var ql = XLists();
        var qfile = new SyncFile(1, qcard, [], [], null, [], Tasks: ql.Tasks, Labels: ql.Labels, Views: ql.Views,
            TaskLog: [new SyncTaskLogItem(new TaskHistoryEntry(G(3001), TaskHistoryKind.Finished, now, XT(3001, "done", TaskBin.Done, 1, 99).Task, now))]);
        var qr = SyncFileBuilder.ForQr(qfile, zone);
        Check("qr: tasks, labels, views and History never go in a QR file", qr.Tasks is null && qr.Labels is null && qr.Views is null && qr.TaskLog is null
            && qfile.Tasks is { Count: > 0 });

        // 3. undo leaves alone what changed since
        var u0 = XNorm(new TaskLists([XT(1, "X task", TaskBin.Sort, 1, 10), XT(2, "Y task", TaskBin.Later, 1, 11)], [], [], []), now);
        var ren = TaskActions.Rename(u0, G(1), "X renamed", now, self);
        var eRen = TaskUndoRules.Capture(u0, ren.Affected, TaskActionKind.Edit, ren.Toast, ren.Lists, now);
        var lRen = XNorm(ren.Lists, now);
        Check("undo/since: a rename takes nothing out of the lists", eRen.Removed is { Count: 0 });

        var phoneDel = lRen with { Tasks = lRen.Tasks.Select(i => i.Id == G(1) ? i.Deleted(now.AddMinutes(1)) : i).ToList() };
        var (eA, _, skA) = TaskUndoRules.ForRestore(eRen, phoneDel, _ => false);
        var rA = XNorm(TaskUndoRules.Restore(phoneDel, eA, self, now.AddMinutes(2)), now.AddMinutes(2));
        Check("undo/since: rename then deleted on the phone -> skipped, not revived", skA.SequenceEqual([G(1)]) && XLive(rA, G(1)) is null);

        var finished = XNorm(TaskActions.Finish(lRen, [G(1)], now.AddMinutes(1), phone).Lists, now.AddMinutes(1));
        var (eB, _, skB) = TaskUndoRules.ForRestore(eRen, finished, _ => false);
        var rB = XNorm(TaskUndoRules.Restore(finished, eB, self, now.AddMinutes(2)), now.AddMinutes(2));
        Check("undo/since: rename then a Shelf finish settled to History -> skipped; no duplicate, History kept",
            skB.Contains(G(1)) && XLive(rB, G(1)) is null && rB.Log.Any(i => i.Id == G(1) && i.Entry.IsLive));

        var (eC, _, skC) = TaskUndoRules.ForRestore(eRen, lRen, id => id == G(1));
        Check("undo/since: a task the session holds (checklist or held copy) is skipped", skC.SequenceEqual([G(1)]) && eC.Tasks.Count == 0 && eC.Log.Count == 0);

        var (eLive, _, skLive) = TaskUndoRules.ForRestore(eRen, lRen, _ => false);
        Check("undo/since: still live and untouched since -> the rename is undone",
            skLive.Count == 0 && XLive(TaskUndoRules.Restore(lRen, eLive, self, now.AddMinutes(1)), G(1))!.Title == "X task");

        var del = TaskActions.Delete(u0, [G(2)], now, self);
        var eDel = TaskUndoRules.Capture(u0, del.Affected, TaskActionKind.Delete, del.Toast, del.Lists, now);
        var lDel = XNorm(del.Lists, now);
        var (eD, _, skD) = TaskUndoRules.ForRestore(eDel, lDel, _ => false);
        Check("undo/since: a delete's own removal comes back whole", eDel.Removed!.Contains(G(2)) && skD.Count == 0
            && XLive(XNorm(TaskUndoRules.Restore(lDel, eD, self, now.AddMinutes(1)), now.AddMinutes(1)), G(2)) is { Title: "Y task" });

        var fin = TaskActions.Finish(u0, [G(1)], now, self);
        var eFin = TaskUndoRules.Capture(u0, fin.Affected, TaskActionKind.Finish, fin.Toast, fin.Lists, now);
        var lFin = XNorm(fin.Lists, now);
        var (eF, _, skF) = TaskUndoRules.ForRestore(eFin, lFin, _ => false);
        var rF = XNorm(TaskUndoRules.Restore(lFin, eF, self, now.AddMinutes(1)), now.AddMinutes(1));
        Check("undo/since: a Shelf finish (settled by the store) is the action's own removal: back whole, its History entry gone",
            eFin.Removed!.Contains(G(1)) && skF.Count == 0 && XLive(rF, G(1)) is { Title: "X task" } && !rF.Log.Any(i => i.Id == G(1) && i.Entry.IsLive));

        var newerLog = lFin with { Log = lFin.Log.Select(i => i.Id == G(1) ? new SyncTaskLogItem(i.Entry with { EditedAt = now.AddMinutes(5) }) : i).ToList() };
        var (_, _, skF2) = TaskUndoRules.ForRestore(eFin, newerLog, _ => false);
        Check("undo/since: a History entry newer than the action's own -> skipped", skF2.SequenceEqual([G(1)]));

        var bulk = TaskActions.Move(u0, [G(1), G(2)], TaskBin.Next, now, self);
        var eBulk = TaskUndoRules.Capture(u0, bulk.Affected, TaskActionKind.Bulk, bulk.Toast, bulk.Lists, now);
        var lBulk = XNorm(bulk.Lists, now);
        var lBulkDel = lBulk with { Tasks = lBulk.Tasks.Select(i => i.Id == G(1) ? i.Deleted(now.AddMinutes(1)) : i).ToList() };
        var (eG, _, skG) = TaskUndoRules.ForRestore(eBulk, lBulkDel, _ => false);
        var rG = XNorm(TaskUndoRules.Restore(lBulkDel, eG, self, now.AddMinutes(2)), now.AddMinutes(2));
        Check("undo/since: partly changed -> the rest is undone, the changed one left alone",
            skG.SequenceEqual([G(1)]) && XLive(rG, G(1)) is null && XLive(rG, G(2))!.Bin == TaskBin.Later);
        Check("undo/since: toast text", TaskToasts.ChangedSince == "Can't undo · it changed since");

        // 4 + 12. pause and step away in a Pomodoro break
        var ps = new PomodoroSettings(TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), 4);
        var bclock = new TestClock(now);
        var be = new AccountabiliBuddy.Core.Engine.SessionEngine(bclock);
        be.StartPomodoro(G(901), ps);
        bclock.Now = now.AddMinutes(25);
        be.Tick();
        DateTimeOffset breakEnd = now.AddMinutes(30);
        Check("break: Pause timer is refused outside focus and planning", be.State.Phase == SessionPhase.ShortBreak && !be.PauseTimer() && !be.State.IsAway);
        bclock.Now = now.AddMinutes(26);
        Check("break: a step away with the Pause setting doesn't freeze the break",
            be.StepAway(AwayKind.Break, keepTimerRunning: false) && !be.State.CountdownFrozen && be.State.AwayPausesInFocus && be.State.PhaseEndsAt == breakEnd);
        bclock.Now = now.AddMinutes(29);
        be.Tick();
        Check("break: still the break before its end, countdown live", be.State.Phase == SessionPhase.ShortBreak && be.State.CountdownTime(bclock.Now) == bclock.Now);
        bclock.Now = now.AddMinutes(31);
        be.Tick();
        Check("break: it ends on time; focus starts paused (still away, Pause setting), frozen from the focus's start",
            be.State.Phase == SessionPhase.Focus && be.State.PhaseStartedAt == breakEnd && be.State.CountdownFrozen && be.State.AwaySince == breakEnd
            && !be.State.AwayTimerRuns && !be.State.AwayPausesInFocus && be.State.PausesEnforcement);
        bclock.Now = now.AddHours(3);
        be.Tick();
        Check("break: while away in focus nothing more runs out", be.State.Phase == SessionPhase.Focus && be.State.PhaseEndsAt == breakEnd + ps.FocusLength);
        be.Return();
        Check("break: back -> the focus gets its full length from the return", be.State.PhaseEndsAt == now.AddHours(3) + ps.FocusLength && !be.State.IsAway);

        var kclock = new TestClock(now);
        var ke = new AccountabiliBuddy.Core.Engine.SessionEngine(kclock);
        ke.StartPomodoro(G(902), ps);
        kclock.Now = now.AddMinutes(25);
        ke.Tick();
        kclock.Now = now.AddMinutes(26);
        ke.StepAway(AwayKind.Break, keepTimerRunning: true);
        kclock.Now = now.AddMinutes(31);
        ke.Tick();
        Check("break: with Keep timer running, focus starts on time and keeps running while away",
            ke.State.Phase == SessionPhase.Focus && ke.State.AwayTimerRuns && !ke.State.CountdownFrozen && !ke.State.AwayPausesInFocus
            && ke.State.PhaseEndsAt == breakEnd + ps.FocusLength);
        ke.Return();
        Check("break: back with the timer running moves nothing", ke.State.PhaseEndsAt == breakEnd + ps.FocusLength);

        var rclock = new TestClock(now);
        var re2 = new AccountabiliBuddy.Core.Engine.SessionEngine(rclock);
        re2.StartPomodoro(G(903), ps);
        rclock.Now = now.AddMinutes(25);
        re2.Tick();
        re2.StepAway(AwayKind.Break, keepTimerRunning: false);
        rclock.Now = now.AddMinutes(28);
        re2.Return();
        Check("break: back before the break ends -> the break end never moved",
            re2.State.PhaseEndsAt == breakEnd && !re2.State.AwayPausesInFocus && !re2.State.IsAway);

        var fclock = new TestClock(now);
        var fe2 = new AccountabiliBuddy.Core.Engine.SessionEngine(fclock);
        fe2.StartPomodoro(G(904), ps);
        Check("focus: a step away with the Pause setting still freezes focus as before",
            fe2.StepAway(AwayKind.Break, keepTimerRunning: false) && fe2.State.CountdownFrozen && !fe2.State.AwayPausesInFocus);
    }
}
