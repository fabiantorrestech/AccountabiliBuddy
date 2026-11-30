using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// Task toasts: timing, the toast clock, task ids for Ctrl+G, toast texts.
/// </summary>
internal static class TaskToastChecks
{
    public static void Run()
    {
        Toasts();
    }

    // Recovered checks, from "M6 task 2: toast timing, the toast tclock, task IDs for Ctrl+G, toast texts".
    private static void Toasts()
    {
        Check("m6t2/toast: 4 s plain, 6 s with Undo, 7 s explanation, 8 s reminders waiting",
            TaskToastTiming.For(TaskToastLength.Plain) == TimeSpan.FromSeconds(4) && TaskToastTiming.For(TaskToastLength.WithUndo) == TimeSpan.FromSeconds(6)
            && TaskToastTiming.For(TaskToastLength.Explanation) == TimeSpan.FromSeconds(7) && TaskToastTiming.For(TaskToastLength.Waiting) == TimeSpan.FromSeconds(8));
        Check("m6t2/toast: the kind from Undo and explains (an explanation wins)",
            TaskToastTiming.LengthOf(false, false) == TaskToastLength.Plain && TaskToastTiming.LengthOf(true, false) == TaskToastLength.WithUndo
            && TaskToastTiming.LengthOf(false, true) == TaskToastLength.Explanation && TaskToastTiming.LengthOf(true, true) == TaskToastLength.Explanation);
        TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
        var tclock = TaskToastClock.Start(S(4), S(10));
        Check("m6t2/tclock: full at the start, half way after 2 s, over after 4 s",
            tclock.Left(S(10)) == 1 && Math.Abs(tclock.Left(S(12)) - 0.5) < 1e-9 && !tclock.IsOver(S(13.9)) && tclock.IsOver(S(14)) && tclock.Left(S(15)) == 0);
        var tpaused = tclock.Pause(S(11));
        Check("m6t2/tclock: tpaused (the pointer on it) it stands still", tpaused.IsPaused && tpaused.Left(S(11)) == tpaused.Left(S(100)) && !tpaused.IsOver(S(100))
            && Math.Abs(tpaused.Left(S(50)) - 0.75) < 1e-9);
        var tresumed = tpaused.Resume(S(20));
        Check("m6t2/tclock: tresumed it runs on from where it stood", !tresumed.IsPaused && Math.Abs(tresumed.Left(S(21)) - 0.5) < 1e-9 && !tresumed.IsOver(S(22.9))
            && tresumed.IsOver(S(23)));
        Check("m6t2/tclock: pausing twice or resuming a running one changes nothing", tpaused.Pause(S(30)) == tpaused && tclock.Resume(S(30)) == tclock);
        Check("m6t2/tclock: a tclock that steps back never adds time", tclock.Elapsed(S(5)) == TimeSpan.Zero && tclock.Left(S(5)) == 1);
        Check("m6t2/tclock: no life is over at once", TaskToastClock.Start(TimeSpan.Zero, S(1)).IsOver(S(1)) && TaskToastClock.Start(TimeSpan.Zero, S(1)).Left(S(1)) == 0);
        Check("m6t2/id: IDs and not IDs", TaskSearch.IsId("142") && TaskSearch.IsId(" 142B ") && TaskSearch.IsId("7") && !TaskSearch.IsId("142 b")
            && !TaskSearch.IsId("draft") && !TaskSearch.IsId("") && !TaskSearch.IsId("b142"));
        Check("m6t2/text: a tick says what the stored finish says", TaskToasts.FinishedTitle("Draft the Q4 planning document now") == "Finished “Draft the Q4 planning docume…”"
            && TaskToasts.Finished([new TaskItem(Guid.NewGuid(), "Fix tray icon", TaskBin.Sort, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)]) == TaskToasts.FinishedTitle("Fix tray icon"),
            TaskToasts.FinishedTitle("Draft the Q4 planning document now"));
        Check("m6t2/text: Copied 142 · title", TaskToasts.Copied("142 · Fix tray icon") == "Copied 142 · Fix tray icon"
            && TaskToasts.Copied("142 · Draft the Q4 planning document now") == "Copied 142 · Draft the Q4 planning …",
            TaskToasts.Copied("142 · Draft the Q4 planning document now"));
    }
}
