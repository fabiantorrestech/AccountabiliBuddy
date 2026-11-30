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
/// The weekly tidy-up.
/// </summary>
internal static class WeeklyTidyUpChecks
{
    public static void Run()
    {
        WeeklyTidyUp();
    }

    // Recovered checks, from "weekly tidy-up".
    private static void WeeklyTidyUp()
    {
        DateOnly wed = new(2026, 11, 11);
        Check("tidy-up: the week starts on the most recent chosen day", TaskTidyUp.PeriodStart(wed, DayOfWeek.Monday) == new DateOnly(2026, 11, 9)
            && TaskTidyUp.PeriodStart(wed, DayOfWeek.Wednesday) == wed && TaskTidyUp.PeriodStart(wed, DayOfWeek.Thursday) == new DateOnly(2026, 11, 5));
        Check("tidy-up: the card shows when on, untouched tasks remain, no session runs and this week isn't handled",
            TaskTidyUp.IsDue(true, wed, DayOfWeek.Monday, null, false, 5) && !TaskTidyUp.IsDue(false, wed, DayOfWeek.Monday, null, false, 5)
            && !TaskTidyUp.IsDue(true, wed, DayOfWeek.Monday, null, true, 5) && !TaskTidyUp.IsDue(true, wed, DayOfWeek.Monday, null, false, 0));
        Check("tidy-up: dismissed (x) for this week it stays away, and comes back on the next chosen day",
            !TaskTidyUp.IsDue(true, wed, DayOfWeek.Monday, new DateOnly(2026, 11, 9), false, 5) && !TaskTidyUp.IsDue(true, new DateOnly(2026, 11, 15), DayOfWeek.Monday, new DateOnly(2026, 11, 9), false, 5)
            && TaskTidyUp.IsDue(true, new DateOnly(2026, 11, 16), DayOfWeek.Monday, new DateOnly(2026, 11, 9), false, 5));
        var x_card = TaskTidyUp.Card(5, 3, DayOfWeek.Monday);
        Check("tidy-up: the card's text", x_card.Title == "5 tasks untouched for 3+ weeks" && x_card.Sub == "About 2 minutes · Mondays");

        var tl = new TaskLists(
        [
            XT(1, "very old", TaskBin.Sort, 1, 1, touchedHoursAgo: 24 * 70),
            XT(2, "old and due soon", TaskBin.Later, 1, 2, touchedHoursAgo: 24 * 30, edit: t => t with { DueOn = new DateOnly(2026, 11, 16) }),
            XT(3, "just old", TaskBin.Next, 1, 3, touchedHoursAgo: 24 * 25),
            XT(4, "old, due soon, and very old", TaskBin.Sort, 2, 4, touchedHoursAgo: 24 * 60, edit: t => t with { DueOn = new DateOnly(2026, 11, 12) }),
            XT(5, "fresh", TaskBin.Sort, 3, 5, touchedHoursAgo: 5),
        ], [], [], []);
        Check("tidy-up: suggested Archive at 8+ weeks, Move to Next when due within 7 days, else Keep (Archive first)",
            TaskTidyUp.Suggest(tl.Tasks[0].Task, now, wed) == TidyUpChoice.Archive && TaskTidyUp.Suggest(tl.Tasks[1].Task, now, wed) == TidyUpChoice.MoveToNext
            && TaskTidyUp.Suggest(tl.Tasks[2].Task, now, wed) == TidyUpChoice.Keep && TaskTidyUp.Suggest(tl.Tasks[3].Task, now, wed) == TidyUpChoice.Archive);
        var plan0 = TaskTidyUp.Start(tl, 3, now, wed)!;
        Check("tidy-up: the plan lists the untouched tasks, longest untouched first, with a suggestion each; none untouched, no plan",
            plan0.Total == 4 && plan0.Items.Select(i => int.Parse(i.TaskId.ToString("D")[^12..])).SequenceEqual([1, 4, 2, 3]) && plan0.Sub(0) == "1 of 4 · untouched 3+ weeks" && TaskTidyUp.Start(tl, 3, now.AddMinutes(0), wed) is not null
            && TaskTidyUp.Start(new TaskLists([tl.Tasks[4]], [], [], []), 3, now, wed) is null);
        // keep
        var kp = TaskTidyUp.Apply(tl, plan0.Items[3], TidyUpChoice.Keep, now, self);
        Check("tidy-up: Keep resets its age and nothing else", TaskUntouched.Of(kp.Lists, 3, now).All(t => t.Id != G(3)) && XLive(kp.Lists, G(3))!.Bin == TaskBin.Next);
        var nx = TaskTidyUp.Apply(tl, plan0.Items[2], TidyUpChoice.MoveToNext, now, self);
        Check("tidy-up: Move to Next puts it in Next", XLive(nx.Lists, G(2))!.Bin == TaskBin.Next && XLive(nx.Lists, G(2))!.Id == G(2));
        var ar = XNorm(TaskTidyUp.Apply(tl, plan0.Items[0], TidyUpChoice.Archive, now, self).Lists, now);
        Check("tidy-up: Archive files it in History as archived", XLive(ar, G(1)) is null && ar.Log.Single(i => i.Id == G(1)).Entry.Kind == TaskHistoryKind.Archived);
        // change the decision: re-applied from the original state
        var ar2 = XNorm(TaskTidyUp.Apply(ar, plan0.Items[0], TidyUpChoice.Delete, now.AddMinutes(1), self).Lists, now.AddMinutes(1));
        Check("tidy-up: changing Archive to Delete leaves one entry, deleted", XLive(ar2, G(1)) is null && ar2.Log.Count(i => i.Id == G(1) && i.Entry.IsLive) == 1 && ar2.Log.Single(i => i.Id == G(1) && i.Entry.IsLive).Entry.Kind == TaskHistoryKind.Deleted);
        var ar3 = XNorm(TaskTidyUp.Apply(ar2, plan0.Items[0], TidyUpChoice.Keep, now.AddMinutes(2), self).Lists, now.AddMinutes(2));
        Check("tidy-up: changing Delete to Keep brings it back whole (own id and number, original bin), touched, no entry",
            XLive(ar3, G(1)) is { Bin: TaskBin.Sort } back1 && back1.Number!.Value == 1 && back1.TouchedAt >= now && !ar3.Log.Any(i => i.Id == G(1) && i.Entry.IsLive));
        var ar4 = XNorm(TaskTidyUp.Apply(nx.Lists, plan0.Items[2], TidyUpChoice.Archive, now, self).Lists, now);
        Check("tidy-up: Move to Next then Archive archives the task as it was originally (Later), not as moved", ar4.Log.Single(i => i.Id == G(2)).Entry.Task.Bin == TaskBin.Later);
        var plan1 = plan0.With(0, TidyUpChoice.Archive).With(1, TidyUpChoice.Keep);
        Check("tidy-up: finishing says how many were decided", plan1.Decided == 2 && TaskToasts.Tidied(plan1.Decided, plan1.Total) == "Tidied 2 of 4 tasks" && TaskToasts.Tidied(5, 5) == "Tidied 5 tasks");
    }
}
