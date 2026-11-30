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
/// The task history (Finished and Deleted entries).
/// </summary>
internal static class TaskHistoryChecks
{
    public static void Run()
    {
        History();
    }

    // Recovered checks, from "history".
    private static void History()
    {
        var base0 = XLists();
        var finished = new TaskHistoryEntry(G(1), TaskHistoryKind.Finished, T(24 * 5), base0.Tasks[0].Task with { Bin = TaskBin.Done, DoneAt = T(24 * 5), PrevBin = TaskBin.Sort }, T(24 * 5));
        var gone20 = new TaskHistoryEntry(G(2), TaskHistoryKind.Deleted, T(24 * 20), base0.Tasks[1].Task, T(24 * 20));
        var arch40 = new TaskHistoryEntry(G(3), TaskHistoryKind.Archived, T(24 * 40), base0.Tasks[2].Task, T(24 * 40));
        var fin31 = new TaskHistoryEntry(G(4), TaskHistoryKind.Finished, T(24 * 31), base0.Tasks[3].Task, T(24 * 31));
        var tomb = new TaskHistoryEntry(G(5), TaskHistoryKind.Deleted, T(24), base0.Tasks[4].Task, T(24)).Deleted(T(1));
        var hl = new TaskLists([], xLabels, [], [new SyncTaskLogItem(finished), new SyncTaskLogItem(gone20), new SyncTaskLogItem(arch40), new SyncTaskLogItem(fin31), new SyncTaskLogItem(tomb)]);
        var listed = TaskHistoryRules.List(hl, now);
        Check("history: lists the last 30 days only (older ones stay stored), finished and removed apart, newest first, tombstones left out",
            listed.Finished.Select(e => e.Id).SequenceEqual([G(1)]) && listed.Removed.Select(e => e.Id).SequenceEqual([G(2)]) && !listed.IsEmpty);

        var normH = XNorm(hl, now);
        Check("history: the 40-day entry is still stored (kept 90 days), the 91-day one would go",
            normH.Log.Any(i => i.Id == G(3)) && XNorm(hl, now.AddDays(60)).Log.All(i => i.Id != G(3)));

        // do again
        var da = TaskHistoryRules.DoAgain(new TaskLists([XT(9, "Existing", TaskBin.Sort, 1, 60)], xLabels, [], [new SyncTaskLogItem(finished with { Task = finished.Task with { Number = new TaskNumber(10), LabelId = xLabWork, Tags = ["a"], Steps = [new TaskStep(G(2101), "done step", T(100)), new TaskStep(G(2102), "step 2")], Highlight = true, DueOn = new DateOnly(2026, 11, 1) } })]), G(1), now, self);
        var daN = XNorm(da.Lists, now);
        TaskItem copy = XLive(daN, da.Affected[0])!;
        Check("history/do again: a new task in Queued with a new id and a number of its own, origin noted",
            da.Changed && copy.Id != G(1) && copy.Bin == TaskBin.Queued && copy.Number!.Value == 61 && copy.Origin == "Done again from 10" && copy.Title == "Alpha task");
        Check("history/do again: label, tags and steps copy (steps open again, new ids); highlight and due do not", copy.LabelId == xLabWork && copy.Tags!.SequenceEqual(["a"])
            && copy.Steps!.Count == 2 && copy.Steps.All(s => !s.IsDone) && copy.Steps[0].Id != G(2101) && !copy.Highlight && copy.DueOn is null);
        Check("history/do again: the finished entry stays (and its number stays taken)", daN.Log.Any(i => i.Id == G(1) && i.Entry.IsLive));
        Check("history/do again: only a finished entry can be done again", !TaskHistoryRules.DoAgain(hl, G(2), now, self).Changed && !TaskHistoryRules.DoAgain(hl, G(99), now, self).Changed);

        // bring x_back
        var bb0 = XLists();
        var del = XNorm(TaskActions.Delete(bb0, [G(2), G(6)], now, self).Lists, now);
        var x_back = TaskHistoryRules.BringBack(del, G(2), now.AddMinutes(5), self);
        var backN = XNorm(x_back.Lists, now.AddMinutes(5));
        Check("history/bring back: a deleted task returns under its own id and number, in its last bin, with everything it had",
            x_back.Changed && XSame(XLive(backN, G(2)), XLive(bb0, G(2))) && XLive(backN, G(2))!.Position == 2 && x_back.Toast == "Brought back “Beta task”");
        Check("history/bring back: its entry goes (History never lists a task that is back)", !backN.Log.Any(i => i.Id == G(2) && i.Entry.IsLive) && TaskHistoryRules.List(backN, now).Removed.All(e => e.Id != G(2)));
        var back6 = XLive(XNorm(TaskHistoryRules.BringBack(del, G(6), now.AddMinutes(5), self).Lists, now.AddMinutes(5)), G(6));
        Check("history/bring back: a task deleted from This session comes back to Queued (a place in a session is the cap's to give)", back6?.Bin == TaskBin.Queued && back6.Number!.Value == 15);
        Check("history/bring back: a finished entry can't be brought back; neither can one whose task is live", !TaskHistoryRules.BringBack(hl, G(1), now, self).Changed && !TaskHistoryRules.BringBack(backN, G(2), now, self).Changed);
        var archived = XNorm(TaskActions.Archive(bb0, [G(3)], now, self).Lists, now);
        Check("history/archive: archived tasks are listed as removed and come back too", TaskHistoryRules.List(archived, now).Removed.Single().Kind == TaskHistoryKind.Archived
            && XLive(XNorm(TaskHistoryRules.BringBack(archived, G(3), now, self).Lists, now), G(3))!.Bin == TaskBin.Next);
        Check("history/numbers: a number given to a deleted task is not given again while its entry is in History",
            XNorm(new TaskLists([XT(70, "New one", TaskBin.Sort, 1, 0, edit: t => t with { Number = null })], [], [], del.Log), now).Tasks.First(i => i.Id == G(70)).Task.Number!.Value > 15);

        // deletes from the old lists are filed too
        var before = new TaskLists([XT(11, "Old list item", TaskBin.Later, 1, 40)], [], [], []);
        var after = new TaskLists([before.Tasks[0].Deleted(now)], [], [], []);
        var filed = TaskHistoryRules.WithDeletions(before, after, new HashSet<Guid> { G(11) }, now);
        Check("history/old lists: a delete from an old list is filed as a deleted entry with the task as it was",
            filed.Log.Single().Entry is { Kind: TaskHistoryKind.Deleted, IsLive: true } e0 && e0.Task.Title == "Old list item" && e0.Task.Number!.Value == 40);
        Check("history/old lists: no entry for a task that is not gone (a move) or already has one",
            TaskHistoryRules.WithDeletions(before, before, new HashSet<Guid> { G(11) }, now).Log.Count == 0 && TaskHistoryRules.WithDeletions(before, filed, new HashSet<Guid> { G(11) }, now).Log.Count == 1);
        var undeleted = new TaskLists([before.Tasks[0]], [], [], filed.Log);
        Check("history/old lists: restored by the old Recently deleted (task live again), the entry goes on normalizing", XNorm(undeleted, now).Log.All(i => !i.Entry.IsLive));
    }
}
