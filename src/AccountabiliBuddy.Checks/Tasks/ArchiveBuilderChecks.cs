using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>AR1-fix Core checks: the Archive builder's rows over the made-up worlds of ArchiveWorld (the parity file is ArchiveBuilderCases).</summary>
internal static class ArchiveBuilderChecks
{
    public static void Run(Action<string, bool, string> report)
    {
        Dictionary<string, ArchiveInput> worlds = ArchiveWorld.Cases().ToDictionary(item => item.Name, item => item.Input);
        ArchiveRows Rows(string name) => ArchiveBuilder.Build(worlds[name]);
        ArchiveTaskRow? Row(ArchiveRows rows, int n) => rows.Tasks.FirstOrDefault(row => row.Id == ArchiveWorld.Id(n));
        ArchiveTaskRow? Sole(ArchiveRows rows) => rows.Tasks.Count == 1 ? rows.Tasks[0] : null;
        void check(string name, bool ok, string detail = "") => report("ar1 " + name, ok, detail);

        // Two PCs: A's session with 2 tasks (1 done) is on B's Archive with "on A".
        ArchiveRows two = Rows("two PCs: A's session shows on B");
        check("received: both tasks of A's session show", two.Tasks.Count == 2, two.Tasks.Count.ToString());
        check("received: source and the PC's name", two.Tasks.All(row => row.Source == ArchiveSource.Received && row.DeviceName == "Work PC" && row.DeviceId == ArchiveWorld.A));
        check("received: the done one is done, the open one is open", Row(two, 1)?.IsDone == true && Row(two, 2)?.IsDone == false);
        check("received: steps come along", Row(two, 1)?.Steps.Count == 2 && Row(two, 2)?.Steps.Count == 1);
        check("received: offers tick and delete, no rename or step edits", two.Tasks.All(row => row.CanTick && row.CanDelete && !row.CanEdit));
        check("received: newest first", two.Tasks.FirstOrDefault()?.Id == ArchiveWorld.Id(1));

        // B ticks A's open task: shown done on B at once.
        ArchiveRows ticked = Rows("B ticks A's open task: done at once");
        check("settled done: the open task is done at the record's time, its steps as the file has them",
            Row(ticked, 2) is { IsDone: true } row2 && row2.DoneAt == ArchiveWorld.T("2026-11-13T09:00:00+00:00") && row2.Steps.All(step => step.DoneAt is null));
        check("settled done: the other task is untouched", Row(ticked, 1)?.DoneAt == ArchiveWorld.T("2026-11-12T16:40:00+00:00"));
        ArchiveRows unticked = Rows("B unticks A's done task");
        check("settled open: the done task is open again, its steps as the file has them", Row(unticked, 1) is { IsDone: false } row1 && row1.Steps.All(step => step.DoneAt is not null));

        // Deleted on B: gone, and listed in Recently deleted with the PC.
        ArchiveRows gone = Rows("deleted on B: gone, listed in Recently deleted");
        check("settled deleted: gone from the tasks", Row(gone, 2) is null && Row(gone, 1) is not null);
        check("settled deleted: listed in Recently deleted with its text and PC, nothing to bring back",
            gone.Deleted.Count == 1 && gone.Deleted[0].Title == "Email Sam" && gone.Deleted[0].DeviceName == "Work PC" && !gone.Deleted[0].CanRestore);
        check("settled moved: still shown as it was", Row(Rows("moved to a list stays shown as it was"), 2) is { IsDone: false });
        check("a removed settle record changes nothing", Row(Rows("a removed settle record changes nothing"), 2) is { IsDone: false });

        // A later-done task deleted or renamed on A.
        ArchiveRows laterGone = Rows("a later-done task deleted on A: gone here too");
        check("later-done deleted: gone from the Archive", Row(laterGone, 31) is null);
        check("later-done deleted: listed once, from the task list, with its History entry", laterGone.Deleted.Count == 1 && laterGone.Deleted[0].EntryId == ArchiveWorld.Id(31) && laterGone.Deleted[0].CanRestore && laterGone.Deleted[0].Source == ArchiveSource.TaskList);
        ArchiveRows renamed = Rows("a later-done task renamed on A: the list's text shows");
        check("later-done renamed: the list's title and steps show", Row(renamed, 32) is { Title: "New name" } renamedRow && renamedRow.Steps.FirstOrDefault()?.Title == "A new step");
        check("later-done renamed: this PC's copy offers no rename", Row(renamed, 32) is { CanEdit: false, CanTick: true, Source: ArchiveSource.Own });

        // A queued task finished on the phone is in Done.
        ArchiveRows phone = Rows("a queued task finished on the phone: in Done");
        check("task list: a finished live task and a finished History entry show as done", Row(phone, 41) is { IsDone: true, Source: ArchiveSource.TaskList } && Row(phone, 43) is { IsDone: true, Source: ArchiveSource.TaskList });
        check("task list: an open task does not show", Row(phone, 42) is null && phone.Tasks.Count == 2);
        check("task list rows offer nothing here (they live on the Tasks page)", phone.Tasks.All(row => !row.CanTick && !row.CanDelete && !row.CanEdit));

        // No duplicate ids; priority own, kept, received, list.
        ArchiveRows one = Rows("no duplicate ids: own wins over kept, received and the list");
        check("dedupe: one row, own title, own source, editable", one.Tasks.Count == 1 && one.Tasks[0] is { Title: "Own title", Source: ArchiveSource.Own, CanEdit: true });
        check("priority: kept over received", Sole(Rows("kept wins over received")) is { Title: "Kept title", Source: ArchiveSource.Kept });
        ArchiveRows kept = Rows("a kept task is shown, ticked and deleted here only");
        check("kept: shown from the PC, no settle overlay, offers no rename", Sole(kept) is { Source: ArchiveSource.Kept, IsDone: false, CanEdit: false, CanTick: true, DeviceName: "Work PC" });
        check("two PCs, one task: lower device id wins, once", Sole(Rows("two PCs hold one task: the lower device id wins")) is { Title: "Work copy" });
        check("a local stub is not shown", Rows("a local stub of another device is not shown").Tasks.Count == 0);
        check("deleted before it was done again: still shown", Rows("deleted before it was done again: still shown").Tasks.Count == 1);
        check("a live open task with a finished entry: no row", Rows("a live task that is open again has no finished entry that counts").Tasks.Count == 0);

        ArchiveRows old = Rows("things age out: deleted 40 days ago, finished 100 days ago");
        check("aging: nothing listed deleted, the old finished task not shown", old.Deleted.Count == 0 && Row(old, 62) is null && Row(old, 2) is null);
        ArchiveRows both = Rows("deleted in the list and in the settle records: one line, the list's");
        check("one Recently deleted line, the list's (it can be brought back)", both.Deleted.Count == 1 && both.Deleted[0].CanRestore && both.Deleted[0].Source == ArchiveSource.TaskList);

        ArchiveRows own = Rows("own session left open and done, newest first, with the category");
        check("own: all editable, newest first", own.Tasks.Count == 3 && own.Tasks.All(row => row.CanEdit && row.Source == ArchiveSource.Own) && own.Tasks[0].Id == ArchiveWorld.Id(73), string.Join(",", own.Tasks.Select(row => row.Title)));
        check("own: category kept for the Archive", Row(own, 71) is { Category: "Work", CategoryColor: "#2F6BEA" });
        // S1: the settle overlay is task-level and never forces steps.
        check("own: a step tick stays after an older settle Open", Row(Rows("a step tick of an own task stays after an older settle record"), 81) is { IsDone: false } own81 && own81.Steps[0].DoneAt is not null && own81.Steps[1].DoneAt is null);
        check("own: a settle Done changes nothing", Row(Rows("an own task done in the copy: a settle Done changes nothing"), 82) is { } own82 && own82.DoneAt == ArchiveWorld.T("2026-11-12T09:30:00+00:00") && own82.Steps[0].DoneAt is null);
        check("received: a step tick stays under a settle Open", Row(Rows("a received step tick stays under a settle Open"), 83) is { IsDone: false } r83 && r83.Steps[0].DoneAt is not null);
        check("received: an open step stays open under a settle Done", Row(Rows("a received open step stays open under a settle Done"), 84) is { IsDone: true } r84 && r84.Steps[0].DoneAt is null);
        check("received: already done keeps its own time under a settle Done", Row(Rows("a received task already done: a settle Done keeps its time"), 85)?.DoneAt == ArchiveWorld.T("2026-11-12T09:30:00+00:00"));
        ArchiveRows running = Rows("a task ticked in the running session is not 'from your task list' yet");
        check("running session: its ticked task is not a task-list row, another finished one is", Row(running, 86) is null && Row(running, 87) is { Source: ArchiveSource.TaskList });
        check("a draft is not history", Rows("a draft is not history").Tasks.Count == 0);
        check("nothing at all", Rows("nothing at all") is { Tasks.Count: 0, Deleted.Count: 0 });

        // Privacy: the builder's rows are data; nothing here writes a log. (The App never logs titles; checked in AppChecks.)
    }
}
