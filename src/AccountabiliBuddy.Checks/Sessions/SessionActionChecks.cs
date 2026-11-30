using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskStoreFixtures;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// Session actions on the task list: swap, focused steps, pause, moves that keep ids, and their fix round.
/// </summary>
internal static class SessionActionChecks
{
    public static void Run()
    {
        SwapFocusPauseAndMoves();
    }

    // Recovered checks, from "M2.2: session actions, swap, focused steps, pause, moves keep ids".
    private static void SwapFocusPauseAndMoves()
    {
        bool Seq(IEnumerable<Guid>? a, params Guid[] b) => (a ?? []).SequenceEqual(b);
        var s1 = new SessionSubtask(G(801), "s1", null);
        var s2 = new SessionSubtask(G(802), "s2", null);
        var s3 = new SessionSubtask(G(803), "s3", null);
        SessionTask stepless = new(G(810), "stepless", null, []);
        SessionTask stepped = new(G(811), "stepped", null, [s1, s2, s3]);
        SessionTask otherTask = new(G(812), "other", null, []);
        SessionChecklist run = new SessionChecklist(null, false, [stepless, stepped]).Started(now) with { ActionCap = 3 };

        Check("actions: a stepless task is one action", SessionActions.ActionsOf(stepless, null) == 1);
        Check("actions: a task with steps and 0 focused is one action", SessionActions.ActionsOf(stepped, []) == 1);
        Check("actions: 1 focused step = 1", SessionActions.ActionsOf(stepped, [G(801)]) == 1);
        Check("actions: 3 focused steps = 3", SessionActions.ActionsOf(stepped, [G(801), G(802), G(803)]) == 3);
        Check("actions: a focused step that is done doesn't count",
            SessionActions.ActionsOf(stepped with { Subtasks = [s1 with { DoneAt = now }, s2, s3] }, [G(801), G(802), G(803)]) == 2);
        Check("actions: a finished task holds one place (stepless or stepped), as a done task always counted",
            SessionActions.ActionsOf(stepless with { DoneAt = now }, null) == 1
            && SessionActions.ActionsOf(stepped with { DoneAt = now, Subtasks = [s1 with { DoneAt = now }, s2 with { DoneAt = now }, s3 with { DoneAt = now }] }, [G(801)]) == 1);
        Check("cap: setting held to 2..5 (default 3)", SessionActions.ClampCap(1) == 2 && SessionActions.ClampCap(9) == 5 && SessionActions.ClampCap(4) == 4 && SessionActions.DefaultCap == 3);

        SessionChecklist joined3 = SessionActions.Joined(run, [G(810), G(811)], 3);
        Check("join: cap 3, a stepless task holds 1 -> the stepped task's first 2 open steps fill the rest",
            Seq(joined3.FocusedSteps, G(801), G(802)) && SessionActions.Used(joined3) == 3, J(joined3.FocusedSteps));
        SessionChecklist joined5 = SessionActions.Joined(run, [G(811)], 5);
        Check("join: cap 5 -> all 3 open steps in focus (4 used)", joined5.FocusedSteps!.Count == 3 && SessionActions.Used(joined5) == 4);
        SessionChecklist joined2 = SessionActions.Joined(run, [G(811)], 2);
        Check("join: cap 2 -> one step in focus (2 used)", Seq(joined2.FocusedSteps, G(801)) && SessionActions.Used(joined2) == 2);
        SessionChecklist crowded = SessionActions.Joined(run with { Tasks = [otherTask, stepless, stepped] }, [G(811)], 2);
        Check("join: no free place still focuses one step (the task holds its place anyway)", Seq(crowded.FocusedSteps, G(801)) && SessionActions.Used(crowded) == 3);
        Check("join: a task done before it joined gets no focus",
            SessionActions.Joined(run with { Tasks = [stepped with { Subtasks = [s1 with { DoneAt = now }], DoneAt = now }] }, [G(811)], 3).FocusedSteps is null);

        IReadOnlyList<SessionSlot> slots3 = SessionActions.Slots(joined3);
        Check("slots: numbered 1-3 in order (stepless, then the two focused steps)",
            slots3.Select(s => (s.Number, s.TaskId, s.StepId)).SequenceEqual([(1, G(810), (Guid?)null), (2, G(811), (Guid?)G(801)), (3, G(811), (Guid?)G(802))]), J(slots3));
        Check("slots: a finished task holds a place but has no number",
            SessionActions.Slots(joined3 with { Tasks = [stepless with { DoneAt = now }, stepped] }).Select(s => s.Number).SequenceEqual([1, 2]));

        (SessionChecklist fullTry, SessionFocusResult fullResult) = SessionActions.Focus(joined3, G(803), 3);
        Check("focus: a 4th action when full is refused (This session is full), nothing changes", fullResult == SessionFocusResult.Full && ReferenceEquals(fullTry, joined3));
        (SessionChecklist roomy, SessionFocusResult roomyResult) = SessionActions.Focus(joined3, G(803), 4);
        Check("focus: with a free place (an approved Add anyway) the step comes into focus", roomyResult == SessionFocusResult.Focused && SessionActions.Used(roomy) == 4);
        Check("focus: a task's first focused step needs no free place", SessionActions.Focus(run, G(802), 1).Result == SessionFocusResult.Focused);

        SessionChecklist refilled = SessionActions.Ticked(joined3, G(801), now, nextStepTakesSlot: true);
        Check("next step takes the slot: ticking focused a puts c in focus (b already was); still 3 used",
            Seq(refilled.FocusedSteps, G(802), G(803)) && SessionActions.Used(refilled) == 3, J(refilled.FocusedSteps));
        SessionChecklist notRefilled = SessionActions.Ticked(joined3, G(801), now, nextStepTakesSlot: false);
        Check("setting off: the finished step leaves focus and its place is free (2 used)", Seq(notRefilled.FocusedSteps, G(802)) && SessionActions.Used(notRefilled) == 2);
        Check("tick: an unfocused step changes no focus", Seq(SessionActions.Ticked(joined3, G(803), now, true).FocusedSteps, G(801), G(802)));
        Check("untick: a step brought back open is not in focus (its task holds its place)", Seq(SessionActions.Ticked(notRefilled, G(801), now, true).FocusedSteps, G(802)));

        (SessionChecklist sw1, Guid? left1) = SessionActions.SwapOut(joined3, slots3[2]);
        Check("swap: a focused step leaves focus while its task keeps another; nothing leaves the checklist",
            left1 is null && Seq(sw1.FocusedSteps, G(801)) && sw1.DroppedOpen == 0 && sw1.Tasks.Count == 2);
        (SessionChecklist sw2, Guid? left2) = SessionActions.SwapOut(sw1, SessionActions.Slots(sw1)[1]);
        Check("swap: the task's last focused step -> the task leaves for Queued, counted as taken off open (ADR 25)",
            left2 == G(811) && sw2.Tasks.All(t => t.Id != G(811)) && sw2.DroppedOpen == 1 && sw2.FocusedSteps is null);
        (SessionChecklist sw3, Guid? left3) = SessionActions.SwapOut(joined3, slots3[0]);
        Check("swap: a stepless task leaves, counted as taken off open", left3 == G(810) && sw3.DroppedOpen == 1 && Seq(sw3.FocusedSteps, G(801), G(802)));

        SessionChecklist over5 = SessionActions.WithFocus(run with { Tasks = [otherTask, stepless, stepped] }, [G(801), G(802), G(803)]);
        SessionChecklist fitted = SessionActions.FittedToCap(over5, 3);
        Check("fit: extra focus trimmed from the end to the cap, the task keeps one step", SessionActions.Used(over5) == 5 && Seq(fitted.FocusedSteps, G(801)) && SessionActions.Used(fitted) == 3);

        // ADR 25 "All tasks done" with focused steps never gets easier.
        SessionChecklist focusDone = SessionActions.Ticked(SessionActions.Ticked(SessionActions.Ticked(joined3, G(810), now, false), G(801), now, false), G(802), now, false);
        Check("all done: every focused step and task ticked, an unfocused step open -> not all done", !focusDone.AllDone && !focusDone.CanEndAtOnce(now.AddMinutes(20)));
        SessionChecklist everyDone = SessionActions.Ticked(focusDone, G(803), now, false);
        Check("all done: with every step ticked it is (after 10 min, made before start)", everyDone.AllDone && everyDone.CanEndAtOnce(now.AddMinutes(20)) && !everyDone.CanEndAtOnce(now.AddMinutes(5)));
        SessionChecklist swappedThenDone = SessionActions.Ticked(sw3, G(811), now, false);
        Check("all done: a task swapped out to Queued means never all done (as parking always did)", swappedThenDone.Tasks.All(t => t.IsDone) && !swappedThenDone.AllDone);
        Check("all done: unchanged by focus (same checklist with no focus)", (everyDone with { FocusedSteps = null }).AllDone == everyDone.AllDone && (focusDone with { FocusedSteps = null }).AllDone == focusDone.AllDone);

        // Pause and step away (the engine, on a test clock).
        var clock = new TestClock(now);
        var engine = new AccountabiliBuddy.Core.Engine.SessionEngine(clock);
        engine.StartManual(G(900), TimeSpan.FromMinutes(30));
        DateTimeOffset end0 = engine.State.PhaseEndsAt!.Value;
        Check("pause: the timer pauses, enforcement keeps running (never held), input can't hold it",
            engine.PauseTimer() && engine.State.IsPaused && engine.State.IsEnforcing && !engine.State.PausesEnforcement && !engine.SetAwayAtDesk(true));
        Check("pause: one at a time (no step away or second pause while paused)", !engine.StepAway(AwayKind.Break, keepTimerRunning: false) && !engine.PauseTimer());
        clock.Now = now.AddMinutes(5);
        Check("pause: the countdown is frozen", engine.State.CountdownTime(clock.Now) == now);
        engine.Return();
        Check("pause: resume moves the end later by the time paused (never sooner)", engine.State.PhaseEndsAt == end0.AddMinutes(5));
        clock.Now = now.AddMinutes(8);
        engine.StepAway(AwayKind.Break, keepTimerRunning: false);
        Check("step away: holds enforcement as before (unchanged)", engine.State.PausesEnforcement);
        clock.Now = now.AddMinutes(10);
        engine.Return();
        Check("step away: back moves the end later by the time away (unchanged, never sooner)", engine.State.PhaseEndsAt == end0.AddMinutes(7));
        var events = new List<SessionEvent>
        {
            new(now, SessionEventKind.Started, SessionMode.Manual, G(900)),
            new(now, SessionEventKind.AwayStarted, SessionMode.Manual, G(900), Reason: nameof(AwayKind.Paused)),
            new(now.AddMinutes(5), SessionEventKind.AwayEnded, SessionMode.Manual, G(900)),
            new(now.AddMinutes(8), SessionEventKind.AwayStarted, SessionMode.Manual, G(900), Reason: nameof(AwayKind.Break)),
            new(now.AddMinutes(10), SessionEventKind.AwayEnded, SessionMode.Manual, G(900)),
            new(now.AddMinutes(37), SessionEventKind.Completed, SessionMode.Manual, G(900)),
        };
        SessionRecord rec = AccountabiliBuddy.Core.Engine.SessionHistoryBuilder.Build(events).Single();
        Check("history: paused and stepped-away stretches logged apart, with their times",
            rec.PausedStretches.Count == 1 && rec.PausedStretches[0].From == now && rec.PausedTime == TimeSpan.FromMinutes(5)
            && rec.SteppedAwayStretches.Count == 1 && rec.SteppedAwayStretches[0].From == now.AddMinutes(8) && rec.AwayTime == TimeSpan.FromMinutes(7), J(rec.Away));

        // PC moves between lists keep the id (ADR 76): the list it goes to adds it with its id first, then the list it leaves drops it.
        DateTimeOffset m1 = now.AddMinutes(30);
        List<TaskLabel> labelList0 = L0.Labels.Select(l => l.Label).ToList();
        TaskItem before11 = In(L0, G(11))!;
        SyncNextTask n11 = TaskFacadeLists.Draft(L0, m1).Single(i => i.Id == G(11));
        var movedLater = new SyncLaterItem(G(11), n11.Title, n11.Subtasks, n11.Category, n11.CategoryColor, n11.EstimateMinutes, n11.Note, null, m1, null, 1000, n11.PlannedFor, Labels: n11.Labels);
        TaskLists M1 = Local(L0, OldTaskFields.Empty with { Later = [movedLater] }, m1);
        TaskLists M2 = Local(M1, OldTaskFields.Empty with { NextTasks = [n11.Deleted(SharedListMerge.NextStamp(m1, n11))] }, m1.AddSeconds(1));
        Check("move: today -> Later keeps id and number; the draft's tombstone is no delete of it",
            In(M2, G(11)) is { IsLive: true, Bin: TaskBin.Later } t11 && t11.Number == before11.Number && t11.CreatedAt == before11.CreatedAt
            && TaskFacadeLists.Later(M2, m1).Any(i => i.Id == G(11)) && TaskFacadeLists.Draft(M2, m1).All(i => i.Id != G(11)), J(In(M2, G(11))));
        SyncLaterItem l20 = TaskFacadeLists.Later(L0, m1).Single(i => i.Id == G(20));
        var toDraft = new SyncNextTask(G(20), l20.Title, null, l20.Category, l20.CategoryColor, l20.Subtasks, m1, null, 900, l20.EstimateMinutes, l20.Note, null, l20.Labels);
        TaskLists M3 = Local(L0, OldTaskFields.Empty with { NextTasks = [toDraft] }, m1);
        TaskLists M4 = Local(M3, OldTaskFields.Empty with { Later = [l20.Deleted(SharedListMerge.NextStamp(m1, l20))] }, m1.AddSeconds(1));
        Check("move: Later -> Today keeps id, number, steps (ids) and due date (old lists can't carry it); Today's bin",
            In(M4, G(20)) is { IsLive: true, Bin: TaskBin.Session or TaskBin.Queued } t20 && t20.Number == In(L0, G(20))!.Number
            && J(t20.Steps!.Select(s => s.Id)) == J(In(L0, G(20))!.Steps!.Select(s => s.Id)) && t20.DueOn == new DateOnly(2026, 11, 20), J(In(M4, G(20))));
        SyncParked c30 = TaskFacadeLists.Parked(L0, m1).Single(i => i.Id == G(30));
        TaskLists M5 = Local(L0, OldTaskFields.Empty with { NextTasks = [new SyncNextTask(G(30), c30.Text, null, null, null, null, m1, null, 901)] }, m1);
        TaskLists M6 = Local(M5, OldTaskFields.Empty with { Parked = [c30 with { DoneAt = m1, EditedAt = SharedListMerge.NextStamp(m1, c30) }] }, m1.AddSeconds(1));
        TaskLists M6d = Local(M5, OldTaskFields.Empty with { Parked = [new SyncParked(G(30), "", c30.CreatedAt, null, m1.AddSeconds(1), m1.AddSeconds(1), c30.Position)] }, m1.AddSeconds(1));
        Check("move: come-back -> Today keeps id; the come-back's tick or delete is no tick or delete of the task",
            In(M6, G(30)) is { IsLive: true, Bin: TaskBin.Session or TaskBin.Queued } && !M6.Log.Any(e => e.Id == G(30) && e.Entry.IsLive)
            && In(M6d, G(30)) is { IsLive: true } && In(M6, G(30))!.Number == In(L0, G(30))!.Number);
        Check("move: a real delete from the task's own list still deletes it",
            In(Local(L0, OldTaskFields.Empty with { Later = [l20.Deleted(SharedListMerge.NextStamp(m1, l20))] }, m1), G(20)) is { IsLive: false });

        // Old fields after the move: the phone that had G11 in its next list sees it once, in Later.
        SyncFile file0 = TaskListRules.WithParts(BaseFile(self, "pc", now), L0, now, zone);
        DateTimeOffset mm2 = m1.AddMinutes(1);
        SyncFile file2 = TaskListRules.WithParts(BaseFile(self, "pc", mm2), M2, mm2, zone);
        Check("old fields after a move: G11 live in later, only a tombstone in nextTasks",
            file2.Later!.Count(i => i.Id == G(11) && i.DeletedAt is null) == 1 && file2.NextTasks!.Where(i => i.Id == G(11)).All(i => i.DeletedAt is not null)
            && file2.NextTasks!.Any(i => i.Id == G(11)), J(file2.NextTasks!.Where(i => i.Id == G(11))));
        List<SyncNextTask> phoneNext = SharedListMerge.Merge(file0.NextTasks!, file2.NextTasks!, mm2);
        List<SyncLaterItem> phoneLater = SharedListMerge.Merge(file0.Later!, file2.Later!, mm2);
        Check("old phone (merges each list): G11 gone from the next list, once in Later, same title",
            phoneNext.Where(i => i.DeletedAt is null).All(i => i.Id != G(11)) && phoneLater.Count(i => i.Id == G(11) && i.DeletedAt is null) == 1
            && phoneLater.Single(i => i.Id == G(11)).Title == before11.Title);
        TaskLists back2 = Norm(TaskListRules.MergeFile(M2, BaseFile(phone, "phone", mm2) with { NextTasks = phoneNext, Later = phoneLater, Parked = file2.Parked }, self, mm2, zone, 3)!, self, mm2);
        Check("old phone echoing its lists back changes nothing (G11 stays in Later)", In(back2, G(11)) is { IsLive: true, Bin: TaskBin.Later } && Sig(back2) == Sig(M2));

        // A running session's task goes back to Queued (swap, pick): same id and number, what the checklist can't hold kept.
        SyncTaskItem held12 = TaskEdits.Edit(L0.Tasks.Single(t => t.Id == G(12)), TaskField.Highlight, In(L0, G(12))! with { Highlight = true }, now, self);
        TaskLists S0 = Norm(L0 with { Tasks = L0.Tasks.Select(t => t.Id == G(12) ? held12 : t).ToList() }, self, now);
        DateTimeOffset sst = now.AddMinutes(40);
        SyncNextTask d12 = TaskFacadeLists.Draft(S0, sst).Single(i => i.Id == G(12));
        TaskLists S1 = Local(S0, OldTaskFields.Empty with { NextTasks = [d12.Deleted(SharedListMerge.NextStamp(sst, d12))] }, sst);
        Check("session start: the draft's task leaves the shared list (tombstone, as before: Q32)", In(S1, G(12)) is { IsLive: false });
        SessionTask run12 = TaskSessionMapper.ToSessionTask(held12.Task, labelList0) with { Title = "N3 renamed in session" };
        DateTimeOffset sb = sst.AddMinutes(5);
        TaskItem back12 = TaskListRules.FromChecklist(run12, held12.Task, TaskBin.Queued, TaskListRules.EndOf(S1, TaskBin.Queued), labelList0, sb);
        TaskLists S2 = Norm(TaskListRules.Place(S1, [back12], new Dictionary<Guid, SyncTaskItem> { [G(12)] = held12 }, self, sb, null), self, sb);
        Check("swap/pick: the task goes back to Queued with its id, number, highlight and label, and the session's rename",
            In(S2, G(12)) is { IsLive: true, Bin: TaskBin.Queued, Highlight: true, Title: "N3 renamed in session" } q12
            && q12.Number == In(L0, G(12))!.Number && q12.LabelId == In(L0, G(12))!.LabelId && q12.PrevBin == TaskBin.Session, J(In(S2, G(12))));
        Check("swap/pick: stamped after the tombstone, so every device takes it back",
            In(S2, G(12))!.EditedAt > In(S1, G(12))!.DeletedAt!.Value
            && SharedListMerge.Merge(S1.Tasks, S2.Tasks, sb).Single(t => t.Id == G(12)).Task.IsLive);
        TaskItem fromPhone = TaskListRules.FromChecklist(new SessionTask(G(820), "from the phone", null, [new SessionSubtask(G(821), "x", null)]), null, TaskBin.Queued,
            TaskListRules.EndOf(S2, TaskBin.Queued), labelList0, sb);
        TaskLists S3 = Norm(TaskListRules.Place(S2, [fromPhone], null, self, sb, null), self, sb);
        Check("remote add when full: a new task in Queued with its step (out of focus) and a number",
            In(S3, G(820)) is { IsLive: true, Bin: TaskBin.Queued } q820 && q820.Steps!.Count == 1 && !q820.Steps[0].Focus && q820.Number is not null
            && TaskFacadeLists.Draft(S3, sb).Any(i => i.Id == G(820)));
        TaskItem focused20 = In(L0, G(20))! with { Steps = In(L0, G(20))!.Steps!.Select(s => s with { Focus = true }).ToList() };
        TaskLists S4 = Norm(TaskListRules.Place(L0, [focused20 with { Bin = TaskBin.Queued, Position = 7 }], null, self, sb, null), self, sb);
        Check("place: a live task moved by a bin edit keeps id and number, stamped by this PC; steps leave focus outside This session",
            In(S4, G(20)) is { Bin: TaskBin.Queued } pp20 && pp20.Number == In(L0, G(20))!.Number && S4.Tasks.Single(t => t.Id == G(20)).Stamps.Bin!.By == self
            && pp20.Steps!.All(s => !s.Focus));

        // ---------- M2.2 fix round ----------
        SessionChecklist doneFirst = joined3 with { Tasks = [stepless with { DoneAt = now }, stepped] };
        (SessionChecklist swDone, Guid? leftDone) = SessionActions.SwapOut(doneFirst, new SessionSlot(1, G(810), null));
        Check("swap (fix): a finished task can't be swapped out (no place freed, no drop)",
            leftDone is null && ReferenceEquals(swDone, doneFirst) && SessionActions.Used(swDone) == SessionActions.Used(doneFirst));
        SessionTask addedInSession = new(G(830), "added during the session", null, [new SessionSubtask(G(831), "step one", now), new SessionSubtask(G(832), "step two", null)]);
        TaskItem parked830 = TaskListRules.FromChecklist(addedInSession, null, TaskBin.Sort, TaskListRules.EndOf(S1, TaskBin.Sort), labelList0, sb);
        TaskLists S5 = Norm(TaskListRules.Place(S1, [parked830], null, self, sb, null), self, sb);
        Check("park (fix): a task added during the session (nothing held) goes to To sort with its title and both steps (ids, tick)",
            In(S5, G(830)) is { IsLive: true, Bin: TaskBin.Sort, Title: "added during the session" } p830 && p830.Steps!.Select(s => s.Id).SequenceEqual([G(831), G(832)])
            && p830.Steps![0].DoneAt == now && p830.Steps!.All(s => !s.Focus) && TaskFacadeLists.Parked(S5, sb).Any(i => i.Id == G(830)));
        TaskLists S6 = Norm(TaskListRules.Place(S5, [parked830], null, self, sb.AddSeconds(1), null), self, sb.AddSeconds(1));
        Check("queue first, then take off (fix): putting the same task in again changes nothing (a retry after a stop is harmless)",
            S6.Tasks.Count(t => t.Id == G(830)) == 1 && In(S6, G(830))!.Number == In(S5, G(830))!.Number && J(In(S6, G(830))!.Steps) == J(In(S5, G(830))!.Steps));

    }
}
