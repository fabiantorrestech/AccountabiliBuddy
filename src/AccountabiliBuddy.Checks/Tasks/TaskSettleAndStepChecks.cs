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
/// Finished Queued tasks settle after their day; step and session-place actions.
/// </summary>
internal static class TaskSettleAndStepChecks
{
    public static void Run()
    {
        SettleAndSteps();
    }

    // Recovered checks, from "M4 (rows, open task, re-check): finished Queued tasks settle after their day; step and session-place actions".
    private static void SettleAndSteps()
    {
        var lq = XLists();
        var tickAt = new DateTimeOffset(2026, 11, 11, 20, 0, 0, TimeSpan.Zero); // 12:00 PM at UTC-8
        var fq = TaskActions.Finish(lq, [G(5)], tickAt, self).Lists;
        var sameDay = TaskListRules.Normalize(fq, self, self, tickAt.AddHours(9), zone);
        Check("m4/settle: a finished Queued task stays in Finished today for the rest of its day",
            XLive(sameDay, G(5))?.Bin == TaskBin.Done && XLive(sameDay, G(5))?.PrevBin == TaskBin.Queued && !sameDay.Log.Any(i => i.Id == G(5)));
        var nextDay = TaskListRules.Normalize(sameDay, self, self, tickAt.AddHours(13), zone);
        Check("m4/settle: once its finish day is over it goes to History as finished",
            XLive(nextDay, G(5)) is null && nextDay.Log.Any(i => i.Id == G(5) && i.Entry.IsLive && i.Entry.Kind == TaskHistoryKind.Finished));
        Check("m4/settle: without a time zone it stays where it is", XLive(TaskListRules.Normalize(fq, self, self, tickAt.AddDays(3)), G(5))?.Bin == TaskBin.Done);
        var fs = TaskActions.Finish(lq, [G(6)], tickAt, self).Lists;
        Check("m4/settle: a finished This-session task is not settled by the day rule",
            XLive(TaskListRules.Normalize(fs, self, self, tickAt.AddDays(2), zone), G(6))?.Bin == TaskBin.Done);

        var ps = TaskActions.PlaceInSession(lq, G(5), tickAt, self);
        Check("m4/place: a Queued task's bin becomes This session (previous bin Queued)",
            ps.Changed && XLive(ps.Lists, G(5))?.Bin == TaskBin.Session && XLive(ps.Lists, G(5))?.PrevBin == TaskBin.Queued);
        Check("m4/place: only Queued tasks are placed", !TaskActions.PlaceInSession(lq, G(1), tickAt, self).Changed);

        var ms = TaskActions.MoveStep(lq, G(2), G(2003), G(2001), false, tickAt, self);
        Check("m4/steps: a step moves before another (letters follow the order)",
            ms.Changed && string.Join(",", XLive(ms.Lists, G(2))!.Steps!.Select(st => st.Id == G(2001) ? "1" : st.Id == G(2002) ? "2" : "3")) == "3,1,2");
        var rs = TaskActions.RemoveStep(lq, G(2), G(2002), tickAt, self);
        var ns = TaskActions.RenameStep(lq, G(2), G(2001), "  renamed  ", tickAt, self);
        Check("m4/steps: remove and rename a step",
            rs.Changed && XLive(rs.Lists, G(2))!.Steps!.Count == 2 && ns.Changed && XLive(ns.Lists, G(2))!.Steps![0].Title == "renamed"
            && !TaskActions.RenameStep(lq, G(2), G(2001), "first step", tickAt, self).Changed);
        var nn = TaskActions.SetNote(lq, G(1), "a note", tickAt, self);
        Check("m4/note: the note is set and stamped as an edit", nn.Changed && XLive(nn.Lists, G(1))?.Note == "a note"
            && nn.Lists.Tasks.First(i => i.Id == G(1)).Stamps != lq.Tasks.First(i => i.Id == G(1)).Stamps);
    }
}
