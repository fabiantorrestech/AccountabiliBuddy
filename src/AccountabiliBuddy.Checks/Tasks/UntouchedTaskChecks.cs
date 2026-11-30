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
/// Untouched tasks.
/// </summary>
internal static class UntouchedTaskChecks
{
    public static void Run()
    {
        Untouched();
    }

    // Recovered checks, from "untouched".
    private static void Untouched()
    {
        var u = new TaskLists(
        [
            XT(1, "touched 20 days ago", TaskBin.Sort, 1, 1, touchedHoursAgo: 24 * 20),
            XT(2, "touched 22 days ago", TaskBin.Next, 1, 2, touchedHoursAgo: 24 * 22),
            XT(3, "touched 70 days ago", TaskBin.Later, 1, 3, touchedHoursAgo: 24 * 70),
            XT(4, "queued old", TaskBin.Queued, 1, 4, touchedHoursAgo: 24 * 70),
            XT(5, "done old", TaskBin.Done, 1, 5, touchedHoursAgo: 24 * 70, edit: t => t with { DoneAt = T(24 * 70) }),
            XT(6, "fresh", TaskBin.Sort, 2, 6, touchedHoursAgo: 2),
        ], [], [], []);
        Check("untouched: whole weeks since the last touch", TaskUntouched.Weeks(u.Tasks[0].Task, now) == 2 && TaskUntouched.Weeks(u.Tasks[1].Task, now) == 3 && TaskUntouched.Weeks(u.Tasks[2].Task, now) == 10 && TaskUntouched.Weeks(u.Tasks[5].Task, now) == 0);
        Check("untouched: 3 weeks (default) finds the Shelf tasks older than that, longest first; Today's bins never", XList(TaskUntouched.Of(u, 3, now)) == "3,2");
        Check("untouched: 2 weeks also finds the 20-day one; 4 weeks only the 70-day one", XList(TaskUntouched.Of(u, 2, now)) == "3,2,1" && XList(TaskUntouched.Of(u, 4, now)) == "3");
        Check("untouched: the setting is 1 to 4 weeks, 3 by default", TaskUntouched.ClampWeeks(0) == 1 && TaskUntouched.ClampWeeks(9) == 4 && TaskUntouched.DefaultWeeks == 3);
        Check("untouched: opening a task touches it", XList(TaskUntouched.Of(TaskActions.Touch(u, G(3), now).Lists, 3, now)) == "2");
        Check("untouched: touching twice at the same moment changes nothing", !TaskActions.Touch(TaskActions.Touch(u, G(3), now).Lists, G(3), now).Changed);
        Check("untouched: an edit, a move and a step tick each touch the task",
            XLive(TaskActions.Rename(u, G(3), "renamed", now, self).Lists, G(3))!.TouchedAt == now
            && XLive(TaskActions.Move(u, [G(3)], TaskBin.Next, now, self).Lists, G(3))!.TouchedAt == now
            && XLive(TaskActions.SetHighlight(u, [G(3)], true, now, self).Lists, G(3))!.TouchedAt == now
            && XLive(TaskActions.TickStep(new TaskLists([XT(7, "s", TaskBin.Sort, 1, 7, touchedHoursAgo: 24 * 70, edit: t => t with { Steps = [new TaskStep(G(2007), "a"), new TaskStep(G(2008), "b")] })], [], [], []), G(7), G(2007), now, self).Lists, G(7))!.TouchedAt == now);
        Check("untouched: the touch survives the merge as the newest of both devices",
            TaskFieldMerge.Merge(u.Tasks, TaskActions.Touch(u, G(3), now).Lists.Tasks.Where(i => i.Id == G(3)), now, self).First(i => i.Id == G(3)).Task.TouchedAt == now);
    }
}
