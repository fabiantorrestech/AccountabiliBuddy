using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;
using static AccountabiliBuddy.Checks.Tasks.TaskConflictItems;
using static AccountabiliBuddy.Checks.Tasks.TaskActionFixtures;

namespace AccountabiliBuddy.Checks.Tasks;

/// <summary>
/// The dialogs' rules: Changed on both devices through the task actions, and the Snooze until picker.
/// </summary>
internal static class TaskDialogRuleChecks
{
    public static void Run()
    {
        ConflictAndSnoozeDialogs();
    }

    // Recovered checks, from "M5 task 3 (dialogs): Changed on both devices through the task actions; the Snooze until picker's rules".
    private static void ConflictAndSnoozeDialogs()
    {
        var cl = TaskLists.Empty with { Tasks = [div1 with { Task = div1.Task with { Bin = TaskBin.Sort, LabelId = xLabWork, Tags = ["ui"], Steps = [new TaskStep(G(9301), "s1", Focus: true)], Reminders = [new TaskReminder(G(9302), TaskReminder.AtStart)] } }] };
        TaskConflict tc = div1.Task.Conflicts![0];
        Guid cid = div1.Id;
        var at = now.AddMinutes(10);
        var keepShown = TaskActions.ResolveConflict(cl, cid, tc, keepOther: false, at, self);
        SyncTaskItem shownItem = keepShown.Lists.Tasks.First(i => i.Id == cid);
        Check("m5/conflict: Keep this keeps the shown title and closes the conflict", keepShown.Changed && shownItem.Task is { Title: "w", Conflicts: null } && keepShown.Toast == "Kept this version", keepShown.Toast);
        Check("m5/conflict: the kept version stays closed against both old copies",
            TaskFieldMerge.MergeItem(shownItem, bDiv).Task is { Title: "w", Conflicts: null } && TaskFieldMerge.MergeItem(a1, shownItem).Task is { Title: "w", Conflicts: null });
        var keepOther = TaskActions.ResolveConflict(cl, cid, tc, keepOther: true, at, self);
        SyncTaskItem otherItem = keepOther.Lists.Tasks.First(i => i.Id == cid);
        Check("m5/conflict: Keep the other version takes it and closes the conflict everywhere",
            keepOther.Changed && otherItem.Task is { Title: "y", Conflicts: null } && TaskFieldMerge.MergeItem(bDiv, otherItem).Task is { Title: "y", Conflicts: null }
            && keepOther.Toast == "Kept the other version");
        Check("m5/conflict: a conflict the task no longer has changes nothing",
            !TaskActions.ResolveConflict(keepShown.Lists, cid, tc, keepOther: true, at, self).Changed
            && !TaskActions.ResolveConflict(cl, G(9999), tc, keepOther: true, at, self).Changed);
        var blank = new TaskConflict(TaskConflict.TitleField, "   ", phone, T(1));
        var bl = cl with { Tasks = [cl.Tasks[0] with { Task = cl.Tasks[0].Task with { Conflicts = [blank] } }] };
        var keepBlank = TaskActions.ResolveConflict(bl, cid, blank, keepOther: true, at, self);
        Check("m5/conflict: a blank other title keeps the shown one", keepBlank.Changed && XLive(keepBlank.Lists, cid) is { Title: "w", Conflicts: null });
        var both = TaskActions.KeepBothVersions(cl, cid, tc, G(9300), at, self);
        TaskItem? copy = XLive(both.Lists, G(9300));
        Check("m5/conflict: Keep both keeps the shown title and puts the other version in Queued",
            both.Changed && XLive(both.Lists, cid) is { Title: "w", Conflicts: null } && copy is { Title: "y", Bin: TaskBin.Queued, Reminders: null, Highlight: false }
            && copy.LabelId == xLabWork && copy.Tags![0] == "ui" && both.Affected.Count == 2 && both.Toast == "Kept both · the other copy is in Queued", both.Toast);
        Check("m5/conflict: the copy's steps are new and out of focus",
            copy?.Steps is [{ Title: "s1", Focus: false } step] && step.Id != G(9301) && copy.Origin!.StartsWith("Other version", StringComparison.Ordinal), copy?.Origin ?? "none");
        Check("m5/conflict: Keep both needs a new id",
            !TaskActions.KeepBothVersions(cl, cid, tc, Guid.Empty, at, self).Changed && !TaskActions.KeepBothVersions(cl, cid, tc, cid, at, self).Changed);
        var nl = TaskLists.Empty with { Tasks = [nDiv] };
        TaskConflict nc = nDiv.Task.Conflicts![0];
        var noteBoth = TaskActions.KeepBothVersions(nl, nDiv.Id, nc, G(9310), at, self);
        var noteOther = TaskActions.ResolveConflict(nl, nDiv.Id, nc, keepOther: true, at, self);
        Check("m5/conflict: a note conflict: Keep both copies the task with the other note; Keep other restores it",
            XLive(noteBoth.Lists, G(9310)) is { Note: "note A" } copyN && copyN.Title == nDiv.Task.Title && XLive(noteBoth.Lists, nDiv.Id) is { Note: null, Conflicts: null }
            && XLive(noteOther.Lists, nDiv.Id) is { Note: "note A", Conflicts: null });

        Check("m5/snooze: typed times read with the AM/PM toggle, 13+ and 0 as the 24-hour clock",
            TaskSnoozePicker.ParseTime("930", false) == new TimeOnly(9, 30) && TaskSnoozePicker.ParseTime("9:30", true) == new TimeOnly(21, 30)
            && TaskSnoozePicker.ParseTime("1530", false) == new TimeOnly(15, 30) && TaskSnoozePicker.ParseTime("12", false) == new TimeOnly(0, 0)
            && TaskSnoozePicker.ParseTime("12", true) == new TimeOnly(12, 0) && TaskSnoozePicker.ParseTime("0015", true) == new TimeOnly(0, 15)
            && TaskSnoozePicker.ParseTime("9", false) == new TimeOnly(9, 0));
        Check("m5/snooze: not a time: empty, minutes over 59, hours over 23, five digits",
            TaskSnoozePicker.ParseTime("", false) is null && TaskSnoozePicker.ParseTime("960", false) is null
            && TaskSnoozePicker.ParseTime("2400", false) is null && TaskSnoozePicker.ParseTime("12345", false) is null);
        Check("m5/snooze: shortcut times written out",
            TaskSnoozePicker.ParseClock("6:00 PM") == new TimeOnly(18, 0) && TaskSnoozePicker.ParseClock("6pm") == new TimeOnly(18, 0)
            && TaskSnoozePicker.ParseClock("6:30p") == new TimeOnly(18, 30) && TaskSnoozePicker.ParseClock("930") == new TimeOnly(9, 30)
            && TaskSnoozePicker.ParseClock("18:00") == new TimeOnly(18, 0) && TaskSnoozePicker.ParseClock("12") == new TimeOnly(12, 0)
            && TaskSnoozePicker.ParseClock("12am") == new TimeOnly(0, 0) && TaskSnoozePicker.ParseClock("13pm") is null && TaskSnoozePicker.ParseClock("soon") is null);
        var today = new DateOnly(2026, 11, 11);
        Check("m5/snooze: a month or day already past rolls to next year; the day stays inside the month",
            TaskSnoozePicker.Upcoming(today, 1, 15) == new DateOnly(2027, 1, 15) && TaskSnoozePicker.Upcoming(today, 11, 5) == new DateOnly(2027, 11, 5)
            && TaskSnoozePicker.Upcoming(today, 11, 20) == new DateOnly(2026, 11, 20) && TaskSnoozePicker.Upcoming(today, 11, 11) == today
            && TaskSnoozePicker.Upcoming(today, 2, 31) == new DateOnly(2027, 2, 28));
        Check("m5/snooze: a typed year is kept unless that day has passed",
            TaskSnoozePicker.Upcoming(today, 3, 1, 2028) == new DateOnly(2028, 3, 1) && TaskSnoozePicker.Upcoming(today, 11, 20, 2025) == new DateOnly(2026, 11, 20));
        IReadOnlyList<DateOnly> grid = TaskSnoozePicker.MonthDays(2026, 11);
        Check("m5/snooze: the month grid is whole weeks from Monday",
            grid.Count == 42 && grid[0] == new DateOnly(2026, 10, 26) && grid[0].DayOfWeek == DayOfWeek.Monday && grid[^1] == new DateOnly(2026, 12, 6),
            grid.Count + " " + grid[0]);
        DateTimeOffset thu9 = new(2026, 11, 12, 9, 0, 0, TimeSpan.FromHours(-8));
        Check("m5/snooze: the status line, with the year only when it isn't this year",
            TaskSnoozePicker.Until(thu9, now, zone) == "Snoozes until Thu, Nov 12 · 9:00 AM"
            && TaskSnoozePicker.Until(thu9.AddYears(1), now, zone) == "Snoozes until Fri, Nov 12, 2027 · 9:00 AM", TaskSnoozePicker.Until(thu9, now, zone));
        bool N(string text, int month, int day, int hour, int minute) =>
            TaskSnoozePicker.Natural(text, now, zone) is { } found && found.Date == new DateOnly(2026, month, day) && found.Time == new TimeOnly(hour, minute);
        Check("m5/snooze: natural typing with a day (now Wed 3:00 PM)",
            N("thu 10:30", 11, 12, 10, 30) && N("tomorrow 9am", 11, 12, 9, 0) && N("fri 3:30 pm", 11, 13, 15, 30) && N("13:00 thu", 11, 12, 13, 0)
            && N("next wed 10", 11, 18, 10, 0) && N("thu at 2", 11, 12, 14, 0));
        Check("m5/snooze: natural typing without a day: the next one ahead",
            N("5pm", 11, 11, 17, 0) && N("9", 11, 11, 21, 0) && N("2", 11, 12, 14, 0) && N("wed 10", 11, 11, 22, 0) && N("10am", 11, 12, 10, 0));
        Check("m5/snooze: natural typing that isn't understood",
            TaskSnoozePicker.Natural("blah 9", now, zone) is null && TaskSnoozePicker.Natural("thu", now, zone) is null
            && TaskSnoozePicker.Natural("tmr 25:00", now, zone) is null && TaskSnoozePicker.Natural("thu 13pm", now, zone) is null);
    }
}
