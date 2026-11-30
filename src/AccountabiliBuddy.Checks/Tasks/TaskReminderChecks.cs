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
/// Task reminders: the engine, front timing and session deferral, reminders and due dates through the task actions, the reminder cards, Can't miss and a Start that found no room.
/// </summary>
internal static class TaskReminderChecks
{
    public static void Run()
    {
        ReminderEngine();
        FrontTimingAndSessionDeferral();
        RemindersAndDueDateThroughActions();
        ReminderCards();
        CantMissAndStartWithoutRoom();
    }

    // Recovered checks, from "M3: task reminders engine".
    private static void ReminderEngine()
    {
        TimeZoneInfo pac = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        DateTimeOffset At(int y, int mo, int d, int h, int mi, TimeZoneInfo z) => TaskReminderTimes.Local(new DateOnly(y, mo, d), new TimeOnly(h, mi), z);
        TaskItem RT(int n, DateOnly? dueOn, TimeOnly? dueAt, params TaskReminder[] rs) =>
            new(G(7000 + n), "rem task " + n, TaskBin.Queued, n, now, now, now, DueOn: dueOn, DueAt: dueAt, Reminders: rs.Length == 0 ? null : rs);
        TaskReminder RM(int n, string rule, DateTimeOffset? at = null, IReadOnlyList<TaskReminderOccurrence>? occ = null) => new(G(7500 + n), rule, at, occ);

        // --- rules ---
        var due = RT(1, new DateOnly(2026, 11, 13), new TimeOnly(17, 40));
        DateTimeOffset dueAt = At(2026, 11, 13, 17, 40, pac);
        DateTimeOffset? Occ(TaskItem t, TaskReminder r) => TaskReminderTimes.Occurrence(t, r, pac);
        Check("rules: at start time = due time", Occ(due, RM(1, TaskReminder.AtStart)) == dueAt);
        Check("rules: 10 min before", Occ(due, RM(1, TaskReminder.TenMinutesBefore)) == dueAt.AddMinutes(-10));
        Check("rules: 1 hour before", Occ(due, RM(1, TaskReminder.OneHourBefore)) == dueAt.AddHours(-1));
        Check("rules: 1 day before at 9:00 AM = the day before, 9:00 AM local", Occ(due, RM(1, TaskReminder.DayBeforeAtNine)) == At(2026, 11, 12, 9, 0, pac));
        var abs = At(2026, 11, 14, 8, 15, pac);
        Check("rules: absolute = its own moment even without a due date", Occ(RT(2, null, null), RM(1, TaskReminder.Absolute, abs)) == abs);
        Check("rules: relative rule without a due date cannot ring", Occ(RT(3, null, null), RM(1, TaskReminder.AtStart)) is null);
        Check("rules: unknown rule from a newer app is kept and not rung", Occ(due, RM(1, "weekly")) is null);
        var allDay = RT(4, new DateOnly(2026, 11, 13), null);
        Check("rules: due date with no time counts as 9:00 AM (at start; 1 hour before)",
            Occ(allDay, RM(1, TaskReminder.AtStart)) == At(2026, 11, 13, 9, 0, pac) && Occ(allDay, RM(1, TaskReminder.OneHourBefore)) == At(2026, 11, 13, 8, 0, pac));

        // --- DST and day boundaries ---
        // Spring forward 2027-03-14: 2:00 AM -> 3:00 AM.
        var springDue = RT(5, new DateOnly(2027, 3, 14), new TimeOnly(3, 5));
        DateTimeOffset spring10 = Occ(springDue, RM(1, TaskReminder.TenMinutesBefore))!.Value;
        Check("dst: 10 min before 3:05 AM after the spring jump is 1:55 AM (real minutes)", TimeZoneInfo.ConvertTime(spring10, pac).ToString("HH:mm") == "01:55");
        var inGap = RT(6, new DateOnly(2027, 3, 14), new TimeOnly(2, 30));
        Check("dst: a due time that does not exist (2:30 AM in the gap) rings at 3:00 AM", TimeZoneInfo.ConvertTime(Occ(inGap, RM(1, TaskReminder.AtStart))!.Value, pac).ToString("HH:mm") == "03:00");
        DateTimeOffset springDay = Occ(springDue, RM(1, TaskReminder.DayBeforeAtNine))!.Value;
        Check("dst: 1 day before at 9:00 AM keeps 9:00 local across the jump (offset -8 the day before)", TimeZoneInfo.ConvertTime(springDay, pac).ToString("HH:mm") == "09:00" && springDay.Offset == TimeSpan.FromHours(-8));
        var springNine = RT(7, new DateOnly(2027, 3, 15), new TimeOnly(10, 0));
        DateTimeOffset springNineAt = Occ(springNine, RM(1, TaskReminder.DayBeforeAtNine))!.Value;
        Check("dst: 1 day before at 9:00 AM on the day of the jump is 9:00 PDT (offset -7)", springNineAt.Offset == TimeSpan.FromHours(-7) && springNineAt.Hour == 9);
        // Fall back 2026-11-01: 2:00 AM -> 1:00 AM; 1:30 AM happens twice.
        var fallDue = RT(8, new DateOnly(2026, 11, 1), new TimeOnly(1, 30));
        DateTimeOffset fall = Occ(fallDue, RM(1, TaskReminder.AtStart))!.Value;
        Check("dst: a time that happens twice (1:30 AM at fall back) means the first one (PDT, -7)", fall.Offset == TimeSpan.FromHours(-7));
        var fall105 = RT(9, new DateOnly(2026, 11, 1), new TimeOnly(1, 5));
        Check("dst: 10 min before 1:05 AM at fall back is real minutes", Occ(fall105, RM(1, TaskReminder.TenMinutesBefore))!.Value == Occ(fall105, RM(1, TaskReminder.AtStart))!.Value.AddMinutes(-10));
        var midnight = RT(10, new DateOnly(2026, 12, 1), new TimeOnly(0, 5));
        Check("day boundary: 10 min before 12:05 AM is 11:55 PM the day before",
            TimeZoneInfo.ConvertTime(Occ(midnight, RM(1, TaskReminder.TenMinutesBefore))!.Value, pac).ToString("yyyy-MM-dd HH:mm") == "2026-11-30 23:55");
        Check("day boundary: 1 day before at 9:00 AM on the 1st is the last day of the month",
            TimeZoneInfo.ConvertTime(Occ(midnight, RM(1, TaskReminder.DayBeforeAtNine))!.Value, pac).ToString("yyyy-MM-dd HH:mm") == "2026-11-30 09:00");

        // --- queue ---
        DateTimeOffset qNow = At(2026, 11, 13, 17, 41, pac);
        var qRing = RT(11, new DateOnly(2026, 11, 13), new TimeOnly(17, 40), RM(11, TaskReminder.AtStart));
        var qFuture = RT(12, new DateOnly(2026, 11, 13), new TimeOnly(20, 0), RM(12, TaskReminder.AtStart));
        var qOld = RT(13, new DateOnly(2026, 11, 13), new TimeOnly(17, 30), RM(13, TaskReminder.AtStart));
        var qCant = RT(14, new DateOnly(2026, 11, 13), new TimeOnly(17, 35), RM(14, TaskReminder.AtStart)) with { CantMiss = true };
        var qDone = RT(15, new DateOnly(2026, 11, 13), new TimeOnly(17, 0), RM(15, TaskReminder.AtStart)) with { Bin = TaskBin.Done, DoneAt = qNow };
        var qDeleted = RT(16, new DateOnly(2026, 11, 13), new TimeOnly(17, 0), RM(16, TaskReminder.AtStart)).Deleted(qNow);
        var qWeek = RT(17, new DateOnly(2026, 11, 10), new TimeOnly(17, 0), RM(17, TaskReminder.AtStart));
        var all = new[] { qRing, qFuture, qOld, qCant, qDone, qDeleted, qWeek };
        var entries = TaskReminderQueue.Entries(all, pac);
        Check("queue: done and deleted tasks give no occurrences", entries.Count == 5 && entries.All(e => e.TaskId != qDone.Id && e.TaskId != qDeleted.Id));
        var dueNow = TaskReminderQueue.Due(entries, qNow);
        Check("queue: due = reached, unhandled, within the look-back; Can't miss first, then oldest first",
            dueNow.Select(e => e.TaskId).SequenceEqual([qCant.Id, qOld.Id, qRing.Id]), string.Join(",", dueNow.Select(e => e.TaskId.ToString()[^2..])));
        Check("queue: next ring is the earliest unhandled time ahead", TaskReminderQueue.NextRingAt(entries, qNow) == At(2026, 11, 13, 20, 0, pac));
        Check("queue: nothing ahead -> null", TaskReminderQueue.NextRingAt(entries.Where(e => e.RingAt <= qNow), qNow) is null);

        // states
        DateTimeOffset dueQ = At(2026, 11, 13, 17, 40, pac);
        TaskItem WithOcc(TaskReminderOccurrence o) => qRing with { Reminders = [RM(11, TaskReminder.AtStart, null, [o])] };
        Check("state: dismissed does not ring", TaskReminderQueue.Due(TaskReminderQueue.Entries([WithOcc(new(dueQ, TaskReminderStatus.Dismissed))], pac), qNow).Count == 0);
        Check("state: started does not ring", TaskReminderQueue.Due(TaskReminderQueue.Entries([WithOcc(new(dueQ, TaskReminderStatus.Started))], pac), qNow).Count == 0);
        Check("state: snoozed into the future does not ring", TaskReminderQueue.Due(TaskReminderQueue.Entries([WithOcc(new(dueQ, TaskReminderStatus.Snoozed, qNow.AddMinutes(5), 1))], pac), qNow).Count == 0);
        var snoozeOver = TaskReminderQueue.Due(TaskReminderQueue.Entries([WithOcc(new(dueQ, TaskReminderStatus.Snoozed, qNow.AddMinutes(-1), 2))], pac), qNow);
        Check("state: a snooze that ended rings again, with its count", snoozeOver.Count == 1 && snoozeOver[0].SnoozeCount == 2 && snoozeOver[0].RingAt == qNow.AddMinutes(-1));
        Check("state: a handled state of an earlier due time is a fresh occurrence of the new due time",
            TaskReminderQueue.Due(TaskReminderQueue.Entries([WithOcc(new(dueQ.AddDays(-1), TaskReminderStatus.Dismissed))], pac), qNow).Count == 1);
        var snoozedNext = TaskReminderQueue.Entries([WithOcc(new(dueQ, TaskReminderStatus.Snoozed, qNow.AddMinutes(5), 1))], pac);
        Check("state: next ring of a snoozed one is the end of the snooze", TaskReminderQueue.NextRingAt(snoozedNext, qNow) == qNow.AddMinutes(5));

        // --- actions (pure, written into the task, stamped) ---
        var lists0 = new TaskLists([new SyncTaskItem(qRing, TaskFieldStamps.None)], [], [], []);
        var entry0 = TaskReminderQueue.Entries([qRing], pac)[0];
        var snoozed1 = TaskReminderActions.Snooze(lists0, entry0, qNow.AddMinutes(10), qNow, self);
        var rt1 = snoozed1.Lists.Tasks[0];
        Check("action: snooze writes the occurrence (snoozed, until, count 1) and stamps Reminders",
            snoozed1.Changed && rt1.Task.Reminders![0].Occurrences![0] is { Status: TaskReminderStatus.Snoozed, SnoozeCount: 1 } o1 && o1.SnoozedUntil == qNow.AddMinutes(10) && rt1.Stamps.Reminders is not null && rt1.Task.EditedAt >= qNow);
        var entry1 = TaskReminderQueue.Entries([rt1.Task], pac)[0];
        var snoozed2 = TaskReminderActions.Snooze(snoozed1.Lists, entry1, qNow.AddMinutes(40), qNow.AddMinutes(10), self);
        var snoozed3 = TaskReminderActions.Snooze(snoozed2.Lists, entry1, qNow.AddMinutes(60), qNow.AddMinutes(40), self);
        Check("action: snoozing again counts (3 snoozes -> count 3 shows the Queued nudge)", snoozed3.Lists.Tasks[0].Task.Reminders![0].Occurrences![0].SnoozeCount == 3);
        var dismissed = TaskReminderActions.Dismiss(snoozed1.Lists, entry1, qNow.AddMinutes(1), self);
        Check("action: dismiss after snooze -> dismissed, count kept, no snooze time", dismissed.Lists.Tasks[0].Task.Reminders![0].Occurrences![0] is { Status: TaskReminderStatus.Dismissed, SnoozeCount: 1, SnoozedUntil: null });
        Check("action: snooze after dismiss changes nothing", !TaskReminderActions.Snooze(dismissed.Lists, entry1, qNow.AddHours(1), qNow, self).Changed);
        var started = TaskReminderActions.Start(lists0, entry0, qNow, self);
        Check("action: start -> started; dismiss/snooze after start change nothing",
            started.Lists.Tasks[0].Task.Reminders![0].Occurrences![0].Status == TaskReminderStatus.Started
            && !TaskReminderActions.Dismiss(started.Lists, entry0, qNow, self).Changed && !TaskReminderActions.Snooze(started.Lists, entry0, qNow.AddHours(1), qNow, self).Changed);
        Check("action: a gone task or reminder changes nothing",
            !TaskReminderActions.Dismiss(lists0, entry0 with { TaskId = G(1) }, qNow, self).Changed && !TaskReminderActions.Dismiss(lists0, entry0 with { ReminderId = G(2) }, qNow, self).Changed);
        Check("action: the ring queue after a dismiss no longer holds it", TaskReminderQueue.Due(TaskReminderQueue.Entries([dismissed.Lists.Tasks[0].Task], pac), qNow).Count == 0);

        // --- two devices ---
        DateTimeOffset s0 = qNow.AddSeconds(10);
        var pcDismiss = TaskReminderActions.Dismiss(lists0, entry0, s0, self).Lists.Tasks[0];
        var phoneUntouched = lists0.Tasks[0];
        var mg1 = TaskFieldMerge.MergeItem(pcDismiss, phoneUntouched);
        var mg2 = TaskFieldMerge.MergeItem(phoneUntouched, pcDismiss);
        Check("merge: dismissed on one device, untouched on the other -> dismissed either way round",
            mg1.Task.Reminders![0].Occurrences![0].Status == TaskReminderStatus.Dismissed && J(mg1.Task.Reminders) == J(mg2.Task.Reminders));
        var pcSnooze = TaskReminderActions.Snooze(lists0, entry0, qNow.AddMinutes(10), s0, self).Lists.Tasks[0];
        var phoneDismissLater = TaskReminderActions.Dismiss(lists0, entry0, s0.AddSeconds(30), phone).Lists.Tasks[0];
        var mg3 = TaskFieldMerge.MergeItem(pcSnooze, phoneDismissLater);
        var mg4 = TaskFieldMerge.MergeItem(phoneDismissLater, pcSnooze);
        Check("merge: snooze on the PC then dismiss later on the phone -> dismissed (newer), same either way",
            mg3.Task.Reminders![0].Occurrences![0].Status == TaskReminderStatus.Dismissed && J(mg3.Task.Reminders) == J(mg4.Task.Reminders));
        Check("merge: after the merge nothing is due here any more (the other device handling it stops the ring)",
            TaskReminderQueue.Due(TaskReminderQueue.Entries([mg3.Task], pac), qNow).Count == 0);
        var phoneSnoozeLater = TaskReminderActions.Snooze(lists0, entry0, qNow.AddMinutes(30), s0.AddSeconds(30), phone).Lists.Tasks[0];
        var m5 = TaskFieldMerge.MergeItem(TaskReminderActions.Dismiss(lists0, entry0, s0, self).Lists.Tasks[0], phoneSnoozeLater);
        Check("merge: dismiss on the PC then a later snooze on the phone -> the snooze (newer) carries its new time",
            m5.Task.Reminders![0].Occurrences![0] is { Status: TaskReminderStatus.Snoozed } o5 && o5.SnoozedUntil == qNow.AddMinutes(30));

        // --- snooze moments ---
        Check("snooze: 5/10/30 minutes from now", TaskSnooze.FromNow(qNow, 5) == qNow.AddMinutes(5) && TaskSnooze.FromNow(qNow, 30) == qNow.AddMinutes(30));
        DateTimeOffset friNoon = At(2026, 11, 13, 12, 0, pac);
        var defaults = TaskSnooze.DefaultShortcuts;
        Check("snooze: defaults are Tonight 6:00 PM, Tomorrow 9:00 AM, Monday 9:00 AM",
            TaskSnooze.Label(defaults[0]) == "Tonight 6:00 PM" && TaskSnooze.Label(defaults[1]) == "Tomorrow 9:00 AM" && TaskSnooze.Label(defaults[2]) == "Monday 9:00 AM");
        Check("snooze: Tonight 6 PM at noon -> today 6 PM; at 7 PM -> not available",
            TaskSnooze.Resolve(defaults[0], friNoon, pac) == At(2026, 11, 13, 18, 0, pac) && TaskSnooze.Resolve(defaults[0], At(2026, 11, 13, 19, 0, pac), pac) is null);
        Check("snooze: Tomorrow 9 AM", TaskSnooze.Resolve(defaults[1], friNoon, pac) == At(2026, 11, 14, 9, 0, pac));
        Check("snooze: Monday 9 AM from a Friday -> the 16th; from a Monday morning -> next Monday (a week on)",
            TaskSnooze.Resolve(defaults[2], friNoon, pac) == At(2026, 11, 16, 9, 0, pac) && TaskSnooze.Resolve(defaults[2], At(2026, 11, 16, 7, 0, pac), pac) == At(2026, 11, 23, 9, 0, pac));
        var thu = new TaskSnoozeShortcut(SnoozeDay.Weekday, new TimeOnly(10, 30), DayOfWeek.Thursday);
        Check("snooze: weekday shortcut (Thursday 10:30 AM) is the next Thursday; a time still ahead today counts",
            TaskSnooze.Resolve(thu, friNoon, pac) == At(2026, 11, 19, 10, 30, pac) && TaskSnooze.Resolve(thu, At(2026, 11, 12, 9, 0, pac), pac) == At(2026, 11, 12, 10, 30, pac)
            && TaskSnooze.Resolve(thu, At(2026, 11, 12, 11, 0, pac), pac) == At(2026, 11, 19, 10, 30, pac) && TaskSnooze.Label(thu) == "Thursday 10:30 AM");
        Check("snooze: absolute date and time; passed -> null", TaskSnooze.Absolute(new DateOnly(2026, 11, 14), new TimeOnly(9, 30), friNoon, pac) == At(2026, 11, 14, 9, 30, pac) && TaskSnooze.Absolute(new DateOnly(2026, 11, 13), new TimeOnly(9, 30), friNoon, pac) is null);
        Check("snooze: picker summary 'Thursday, Nov 12th · 9:00 AM' (no year this year; year when another)",
            TaskSnooze.Summary(At(2026, 11, 12, 9, 0, pac), friNoon, pac) == "Thursday, Nov 12th · 9:00 AM" && TaskSnooze.Summary(At(2027, 1, 1, 21, 5, pac), friNoon, pac) == "Friday, Jan 1st, 2027 · 9:05 PM",
            TaskSnooze.Summary(At(2027, 1, 1, 21, 5, pac), friNoon, pac));
        Check("snooze: ordinals 1st 2nd 3rd 4th 11th 12th 13th 21st 22nd 23rd",
            string.Join(" ", new[] { 1, 2, 3, 4, 11, 12, 13, 21, 22, 23 }.Select(TaskSnooze.Ordinal)) == "1st 2nd 3rd 4th 11th 12th 13th 21st 22nd 23rd");
        Check("text: 12-hour everywhere (no 24-hour times)",
            TaskSnooze.Clock(new TimeOnly(0, 5)) == "12:05 AM" && TaskSnooze.Clock(new TimeOnly(13, 0)) == "1:00 PM"
            && TaskReminderText.Rule(entry0 with { Rule = TaskReminder.DayBeforeAtNine }, pac) == "1 day before at 9:00 AM"
            && TaskReminderText.Rule(entry0 with { Rule = TaskReminder.Absolute, Due = At(2026, 11, 13, 17, 30, pac) }, pac) == "at 5:30 PM"
            && TaskReminderText.Rule(entry0, pac) == "at start time");

        // --- ring policy ---
        var pol = new TaskReminderRingPolicy();
        Check("ring: rises from a quarter of 70% to 70% over 30 s", pol.VolumeAt(TimeSpan.Zero, false) == 18 && pol.VolumeAt(TimeSpan.FromSeconds(15), false) is >= 43 and <= 45 && pol.VolumeAt(TimeSpan.FromSeconds(45), false) == 70);
        Check("ring: rising off -> the set volume at once; Can't miss -> 100 at once", new TaskReminderRingPolicy(RisingVolume: false).VolumeAt(TimeSpan.Zero, false) == 70 && pol.VolumeAt(TimeSpan.Zero, true) == 100);
        Check("ring: dismiss protection 5 s by default, 10 s choice, off -> 0, odd value snaps to a choice",
            pol.DismissWait() == TimeSpan.FromSeconds(5) && new TaskReminderRingPolicy(DismissProtectSeconds: 10).DismissWait() == TimeSpan.FromSeconds(10)
            && new TaskReminderRingPolicy(DismissProtect: false).DismissWait() == TimeSpan.Zero && new TaskReminderRingPolicy(DismissProtectSeconds: 4).DismissWait() == TimeSpan.FromSeconds(3));
        Check("ring: Can't miss needs a hold, a normal reminder does not", pol.HoldRequired(true) == TimeSpan.FromSeconds(2) && pol.HoldRequired(false) == TimeSpan.Zero);
        Check("ring: stops after 10 min by default (1/5/10/30), Can't miss rings 30 min and repeats faster",
            pol.StopAfter(false) == TimeSpan.FromMinutes(10) && new TaskReminderRingPolicy(StopAfterMinutes: 1).StopAfter(false) == TimeSpan.FromMinutes(1) && pol.StopAfter(true) == TimeSpan.FromMinutes(30)
            && pol.RepeatEvery(true) < pol.RepeatEvery(false));

        // --- ring even when muted (decisions) ---
        var muted = new AccountabiliBuddy.Core.Ports.MasterVolumeState("dev", 0.3f, true);
        var raise1 = MasterVolumePlan.Raise(muted, 70);
        Check("muted: muted and quiet -> raised to 70% and unmuted on the same output", raise1 is { Muted: false, DeviceId: "dev" } r1 && Math.Abs(r1.Level - 0.7f) < 0.001f);
        Check("muted: muted but louder than the ring -> unmuted, level kept", MasterVolumePlan.Raise(new("dev", 0.9f, true), 70) is { Muted: false, Level: 0.9f });
        Check("muted: loud enough and unmuted -> nothing to change (never lowers)", MasterVolumePlan.Raise(new("dev", 0.8f, false), 70) is null);
        Check("muted: quiet, not muted -> raised", MasterVolumePlan.Raise(new("dev", 0.2f, false), 50) is { Muted: false } r2 && Math.Abs(r2.Level - 0.5f) < 0.001f);
        Check("muted: restore only when the output still is as the raise left it",
            MasterVolumePlan.ShouldRestore(raise1!, raise1) && MasterVolumePlan.ShouldRestore(raise1!, raise1! with { Level = raise1!.Level + 0.01f })
            && !MasterVolumePlan.ShouldRestore(raise1!, raise1 with { Level = 0.2f }) && !MasterVolumePlan.ShouldRestore(raise1!, raise1 with { Muted = true })
            && !MasterVolumePlan.ShouldRestore(raise1!, raise1 with { DeviceId = "headphones" }) && !MasterVolumePlan.ShouldRestore(raise1!, null));
    }

    // Recovered checks, from "M3 fix round: front timing, session deferral".
    private static void FrontTimingAndSessionDeferral()
    {
        TimeZoneInfo z = TimeZoneInfo.Utc;
        DateTimeOffset n0 = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        TaskReminderEntry E(int i, bool cant, int minsAgo) => new(G(8000 + i), G(8100 + i), TaskReminder.AtStart, n0.AddMinutes(-minsAgo), TaskReminderStatus.Up, n0.AddMinutes(-minsAgo), 0, cant);
        var dueList = TaskReminderQueue.Due(new[] { E(1, false, 5), E(2, true, 1), E(3, false, 9) }, n0);
        Check("defer: no session -> everything rings, Can't miss first then oldest",
            TaskReminderQueue.Ringable(dueList, false, TaskReminderDuringSession.WaitUntilEnd).Select(e => e.TaskId).SequenceEqual([G(8002), G(8003), G(8001)]));
        Check("defer: in a session, wait -> only Can't miss rings; the others are held",
            TaskReminderQueue.Ringable(dueList, true, TaskReminderDuringSession.WaitUntilEnd).Select(e => e.TaskId).SequenceEqual([G(8002)]));
        Check("defer: in a session, remind quietly -> all of them ring", TaskReminderQueue.Ringable(dueList, true, TaskReminderDuringSession.RemindQuietly).Count == 3);
        Check("defer: default setting is wait until the session ends", new TaskReminderRingPolicy() is not null && default(TaskReminderDuringSession) == TaskReminderDuringSession.WaitUntilEnd);
        var held = TaskReminderQueue.Ringable(dueList, true, TaskReminderDuringSession.WaitUntilEnd);
        var afterEnd = TaskReminderQueue.Ringable(TaskReminderQueue.Due(new[] { E(1, false, 5), E(2, true, 1), E(3, false, 9) }, n0.AddMinutes(30)), false, TaskReminderDuringSession.WaitUntilEnd);
        Check("defer: held ones are still unhandled and, when the session ends, come in due order (oldest first, Can't miss first)",
            held.Count == 1 && afterEnd.Select(e => e.TaskId).SequenceEqual([G(8002), G(8003), G(8001)]) && afterEnd.All(e => !e.Handled));
        Check("defer: after a restart mid-session (state is only the task) the same queue comes up at the end",
            TaskReminderQueue.Ringable(TaskReminderQueue.Due(new[] { E(1, false, 5), E(3, false, 9) }, n0), true, TaskReminderDuringSession.WaitUntilEnd).Count == 0
            && TaskReminderQueue.Ringable(TaskReminderQueue.Due(new[] { E(1, false, 5), E(3, false, 9) }, n0), false, TaskReminderDuringSession.WaitUntilEnd).Count == 2);

        var p = new TaskReminderRingPolicy();
        Check("front: dismiss wait counts from the time at the front (4 s in -> 1 s left; 6 s in -> none)",
            p.DismissLeft(TimeSpan.FromSeconds(4)) == TimeSpan.FromSeconds(1) && p.DismissLeft(TimeSpan.FromSeconds(6)) <= TimeSpan.Zero && p.DismissLeft(TimeSpan.Zero) == TimeSpan.FromSeconds(5));
        Check("front: ring time is used up only after the full stop-after at the front (10 min; Can't miss 30)",
            !p.Expired(TimeSpan.FromMinutes(9.9), false) && p.Expired(TimeSpan.FromMinutes(10), false) && !p.Expired(TimeSpan.FromMinutes(10), true) && p.Expired(TimeSpan.FromMinutes(30), true));
        Check("front: dismiss protection off -> Dismiss works at once", new TaskReminderRingPolicy(DismissProtect: false).DismissLeft(TimeSpan.Zero) <= TimeSpan.Zero);
    }

    // Recovered checks, from "M5 task 2 (menus): reminders & due date through the task actions".
    private static void RemindersAndDueDateThroughActions()
    {
        var lr = XLists();
        var at = now.AddMinutes(7);
        var r1 = TaskActions.AddReminder(lr, G(1), G(8001), TaskReminder.TenMinutesBefore, null, TaskCalendarDestination.GoogleCalendar, at, self);
        var m5r1 = XLive(r1.Lists, G(1));
        Check("m5/rem: a first reminder is added, stamped, and takes the calendar default",
            r1.Changed && m5r1?.Reminders is [{ Rule: TaskReminder.TenMinutesBefore, At: null }] && m5r1.Calendar
            && r1.Lists.Tasks.First(i => i.Id == G(1)).Stamps.Of(TaskField.Reminders)?.At == at && r1.Toast == "Reminder added · also on Google Calendar", r1.Toast);
        var r1n = TaskActions.AddReminder(lr, G(1), G(8001), TaskReminder.AtStart, null, TaskCalendarDestination.Nowhere, at, self);
        Check("m5/rem: with \"Nowhere\" the first reminder leaves the switch off", r1n.Changed && XLive(r1n.Lists, G(1))!.Calendar == false && r1n.Toast == "Reminder added");
        var r2 = TaskActions.AddReminder(r1.Lists, G(1), G(8002), TaskReminder.TenMinutesBefore, null, TaskCalendarDestination.GoogleCalendar, at, self);
        Check("m5/rem: the same relative rule twice is refused", !r2.Changed);
        var off = TaskActions.SetCalendar(r1.Lists, [G(1)], false, at, self);
        var r3 = TaskActions.AddReminder(off.Lists, G(1), G(8003), TaskReminder.OneHourBefore, null, TaskCalendarDestination.GoogleCalendar, at, self);
        Check("m5/rem: a second reminder keeps the switch the user set (off)", off.Changed && r3.Changed && XLive(r3.Lists, G(1))!.Calendar == false
            && XLive(r3.Lists, G(1))!.Reminders!.Count == 2 && off.Toast == "Taken off Google Calendar");
        var m5full = lr;
        string[] rules = [TaskReminder.AtStart, TaskReminder.TenMinutesBefore, TaskReminder.OneHourBefore, TaskReminder.DayBeforeAtNine];
        for (int i = 0; i < rules.Length; i++)
        {
            m5full = TaskActions.AddReminder(m5full, G(3), G(8100 + i), rules[i], null, TaskCalendarDestination.Nowhere, at, self).Lists;
        }

        m5full = TaskActions.AddReminder(m5full, G(3), G(8110), TaskReminder.Absolute, at.AddDays(1), TaskCalendarDestination.Nowhere, at, self).Lists;
        var sixth = TaskActions.AddReminder(m5full, G(3), G(8111), TaskReminder.Absolute, at.AddDays(2), TaskCalendarDestination.Nowhere, at, self);
        Check("m5/rem: five reminders at most", XLive(m5full, G(3))!.Reminders!.Count == 5 && !sixth.Changed);
        Check("m5/rem: an absolute reminder needs its moment; an unknown rule is refused",
            !TaskActions.AddReminder(lr, G(3), G(8120), TaskReminder.Absolute, null, TaskCalendarDestination.Nowhere, at, self).Changed
            && !TaskActions.AddReminder(lr, G(3), G(8121), "everyHour", null, TaskCalendarDestination.Nowhere, at, self).Changed);
        var rm = TaskActions.RemoveReminder(r1.Lists, G(1), G(8001), at, self);
        Check("m5/rem: removing the last reminder leaves none", rm.Changed && XLive(rm.Lists, G(1))!.Reminders is null && rm.Toast == "Reminder removed"
            && !TaskActions.RemoveReminder(rm.Lists, G(1), G(8001), at, self).Changed);
        var due = TaskActions.SetDue(lr, [G(2)], new DateOnly(2026, 11, 13), new TimeOnly(17, 0), TaskCalendarDestination.GoogleCalendar, at, self);
        Check("m5/due: Done by with a time, 12-hour toast, calendar default on a first due date",
            due.Changed && XLive(due.Lists, G(2)) is { DueOn: { Day: 13 }, DueAt: { Hour: 17 }, Calendar: true } && due.Toast == "Done by Fri 11/13 5:00 PM", due.Toast);
        var redue = TaskActions.SetDue(lr, [G(4)], new DateOnly(2026, 11, 16), null, TaskCalendarDestination.GoogleCalendar, at, self);
        Check("m5/due: a task that already had a due date keeps its switch (off)", redue.Changed && XLive(redue.Lists, G(4)) is { Calendar: false, DueAt: null } && redue.Toast == "Done by Mon 11/16");
        var nodue = TaskActions.SetDue(due.Lists, [G(2)], null, new TimeOnly(9, 0), TaskCalendarDestination.GoogleCalendar, at, self);
        Check("m5/due: no due date clears the time too", nodue.Changed && XLive(nodue.Lists, G(2)) is { DueOn: null, DueAt: null } && nodue.Toast == "Due date removed");
        var cm = TaskActions.SetCantMiss(lr, [G(1), G(3)], true, at, self);
        Check("m5/rem: Can't miss on several tasks is one result touching each", cm.Changed && cm.Affected.Count == 2 && XLive(cm.Lists, G(3))!.CantMiss
            && !TaskActions.SetCantMiss(cm.Lists, [G(1)], true, at, self).Changed);
        var undoRem = XNorm(TaskUndoRules.Restore(r1.Lists, TaskUndoRules.Capture(lr, r1.Affected, TaskActionKind.Edit, r1.Toast, r1.Lists, at), self, at.AddMinutes(1)), at.AddMinutes(1));
        Check("m5/rem: undo takes the reminder and the switch back", XLive(undoRem, G(1)) is { Reminders: null, Calendar: false });
        var dueRing = TaskReminderTimes.Occurrence(XLive(due.Lists, G(2))! with { Reminders = null }, new TaskReminder(G(8200), TaskReminder.TenMinutesBefore), TimeZoneInfo.Utc);
        Check("m5/rem: a reminder rings against the due date set here", dueRing == new DateTimeOffset(2026, 11, 13, 16, 50, 0, TimeSpan.Zero));
    }

    private static void ReminderCards()
    {
        // M6 task 1: the reminder cards (TaskReminderCard), pure.
        TimeZoneInfo rz = TimeZoneInfo.Utc;
        DateTimeOffset rnow = new(2026, 11, 11, 17, 0, 0, TimeSpan.Zero); // Wednesday
        TaskReminderEntry RE(string rule, DateTimeOffset due, int snoozes = 0, bool cantMiss = false) =>
            new(Guid.NewGuid(), Guid.NewGuid(), rule, due, TaskReminderStatus.Up, due, snoozes, cantMiss);

        var m6plain = RE(TaskReminder.AtStart, rnow);
        Check("m6/card: head with the ones waiting", TaskReminderCard.Head(m6plain, rz, 5) == "Reminder · at start time · 5 more", TaskReminderCard.Head(m6plain, rz, 5));
        Check("m6/card: Can't miss head, none waiting", TaskReminderCard.Head(RE(TaskReminder.TenMinutesBefore, rnow, cantMiss: true), rz, 0) == "Can't miss · 10 min before");
        Check("m6/card: snoozed 3 times in the head", TaskReminderCard.Head(RE(TaskReminder.AtStart, rnow, 3), rz, 1) == "Reminder · at start time · snoozed 3 times · 1 more");
        Check("m6/card: meta label · limit · number", TaskReminderCard.Meta("AI", "50 min", "150") == "AI · 50 min · 150");
        Check("m6/card: meta without label or limit", TaskReminderCard.Meta(null, null, "150", "") == "No label · 150", TaskReminderCard.Meta(null, null, "150", ""));
        var (m6d1, m6s1) = TaskReminderCard.Clock(new DateTimeOffset(2026, 11, 11, 17, 30, 0, TimeSpan.Zero), rz);
        var (m6d2, m6s2) = TaskReminderCard.Clock(new DateTimeOffset(2026, 11, 11, 0, 5, 0, TimeSpan.Zero), rz);
        Check("m6/card: big clock 12-hour with AM/PM apart", m6d1 == "5:30" && m6s1 == "PM" && m6d2 == "12:05" && m6s2 == "AM", $"{m6d1} {m6s1} {m6d2} {m6s2}");
        var m6today = new DateOnly(2026, 11, 11);
        Check("m6/card: due m6today with a time", TaskReminderCard.DueText(m6today, new TimeOnly(17, 40), rnow, rz) == "due 5:40 PM");
        Check("m6/card: due tomorrow, whole day", TaskReminderCard.DueText(m6today.AddDays(1), null, rnow, rz) == "due tomorrow");
        Check("m6/card: due another day with a time", TaskReminderCard.DueText(m6today.AddDays(2), new TimeOnly(9, 0), rnow, rz) == "due Fri 11/13 9:00 AM",
            TaskReminderCard.DueText(m6today.AddDays(2), new TimeOnly(9, 0), rnow, rz) ?? "null");
        Check("m6/card: no due date, no due text", TaskReminderCard.DueText(null, null, rnow, rz) is null);
        Check("m6/card: list time m6today and another day",
            TaskReminderCard.ListTime(new DateTimeOffset(2026, 11, 11, 14, 50, 0, TimeSpan.Zero), rnow, rz) == "2:50 PM"
            && TaskReminderCard.ListTime(new DateTimeOffset(2026, 11, 10, 14, 50, 0, TimeSpan.Zero), rnow, rz) == "Tue 2:50 PM");
        Check("m6/card: first rang", TaskReminderCard.FirstRang(RE(TaskReminder.AtStart, new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.Zero), 3), rnow, rz) == "first rang 10:00 AM");
        var m6snoozed = RE(TaskReminder.AtStart, rnow, 3);
        Check("m6/card: nudge after 3 snoozes for a Shelf task only",
            TaskReminderCard.ShowsNudge(m6snoozed, TaskBin.Later) && TaskReminderCard.ShowsNudge(m6snoozed, TaskBin.Sort) && TaskReminderCard.ShowsNudge(m6snoozed, TaskBin.Next)
            && !TaskReminderCard.ShowsNudge(m6snoozed, TaskBin.Queued) && !TaskReminderCard.ShowsNudge(m6snoozed, TaskBin.Session)
            && !TaskReminderCard.ShowsNudge(m6snoozed, null) && !TaskReminderCard.ShowsNudge(RE(TaskReminder.AtStart, rnow, 2), TaskBin.Later));
        var m6cm = RE(TaskReminder.AtStart, rnow, cantMiss: true);
        Check("m6/card: full screen: Can't miss always; Always full screen only outside a session",
            TaskReminderCard.ShowsFullScreen(m6cm, TaskReminderDisplay.Toast, true)
            && TaskReminderCard.ShowsFullScreen(m6plain, TaskReminderDisplay.FullScreen, false)
            && !TaskReminderCard.ShowsFullScreen(m6plain, TaskReminderDisplay.FullScreen, true)
            && !TaskReminderCard.ShowsFullScreen(m6plain, TaskReminderDisplay.Toast, false));
        Check("m6/card: behind cards 0-3", TaskReminderCard.Behind(0) == 0 && TaskReminderCard.Behind(2) == 2 && TaskReminderCard.Behind(5) == 3);
        Check("m6/card: ‹ › wrap round", TaskReminderCard.Step(0, -1, 6) == 5 && TaskReminderCard.Step(5, 1, 6) == 0 && TaskReminderCard.Step(2, 1, 6) == 3
            && TaskReminderCard.Position(0, 6) == "1/6");
        string[] m6keys = ["a", "b", "c", "d"];
        Check("m6/card: the shown card stays shown when one before it leaves", TaskReminderCard.KeepIndex(m6keys, 2, ["a", "c", "d"]) == 1);
        Check("m6/card: a handled card is followed by the next", TaskReminderCard.KeepIndex(m6keys, 1, ["a", "c", "d"]) == 1);
        Check("m6/card: the last handled shows the new last", TaskReminderCard.KeepIndex(m6keys, 3, ["a", "b", "c"]) == 2 && TaskReminderCard.KeepIndex(m6keys, 3, []) == 0);
        var m6policy = new TaskReminderRingPolicy();
        var w0 = TaskReminderCard.Dismiss(m6policy, TimeSpan.Zero, false);
        var w1 = TaskReminderCard.Dismiss(m6policy, TimeSpan.FromSeconds(4.2), false);
        var w2 = TaskReminderCard.Dismiss(m6policy, TimeSpan.FromSeconds(5), false);
        var w3 = TaskReminderCard.Dismiss(m6policy, TimeSpan.FromSeconds(6), true);
        var w4 = TaskReminderCard.Dismiss(m6policy, TimeSpan.FromSeconds(2), true);
        var w5 = TaskReminderCard.Dismiss(m6policy with { DismissProtect = false }, TimeSpan.Zero, false);
        Check("m6/card: dismiss waits with a countdown", w0.Waiting && w0.Text == "Dismiss in 5 s" && w1.Waiting && w1.Text == "Dismiss in 1 s", $"{w0.Text} {w1.Text}");
        Check("m6/card: after the wait a m6plain Dismiss", !w2.Waiting && w2.Hold == TimeSpan.Zero && w2.Text == "Dismiss");
        Check("m6/card: Can't miss waits, then needs a 2 s hold", w4.Waiting && w4.Text == "Dismiss in 3 s" && !w3.Waiting && w3.Hold == TimeSpan.FromSeconds(2) && w3.Text == "Hold to dismiss",
            $"{w4.Text} {w3.Text}");
        Check("m6/card: protection off, Dismiss at once", !w5.Waiting && w5.Text == "Dismiss");
        var m6all = TaskReminderCard.DismissAll([m6plain, m6cm, m6snoozed]);
        Check("m6/card: Dismiss all leaves Can't miss ones", m6all.Count == 2 && !m6all.Any(entry => entry.CantMiss));
    }

    private static void CantMissAndStartWithoutRoom()
    {
        // M6 milestone review: no Add to Queued on a Can't miss; a Start that found no room puts the reminder's state back.
        Guid rvSelf = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000006a1");
        Guid rvId = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000006a2");
        Guid rvRem = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000006a3");
        DateTimeOffset rvNow = new(2026, 11, 11, 17, 0, 0, TimeSpan.Zero);
        var rvAdded = TaskActions.Add(TaskLists.Empty, rvId, "remind me", TaskBin.Later, null, null, null, null, rvNow, rvSelf);
        var rvLists = TaskActions.AddReminder(rvAdded.Lists, rvId, rvRem, TaskReminder.Absolute, rvNow.AddMinutes(1), TaskCalendarDestination.Nowhere, rvNow, rvSelf).Lists;
        TaskItem RvTask(TaskLists l) => l.Tasks.First(item => item.Id == rvId).Task;
        TaskReminderOccurrence? RvOcc(TaskLists l) => RvTask(l).Reminders?[0].Occurrences?.FirstOrDefault();
        TaskReminderEntry rvEntry = TaskReminderQueue.Entries([RvTask(rvLists)], TimeZoneInfo.Utc)[0];

        Check("m6rev/nudge: never on a Can't miss, even snoozed 3 times on the Shelf",
            !TaskReminderCard.ShowsNudge(rvEntry with { SnoozeCount = 3, CantMiss = true }, TaskBin.Later) && TaskReminderCard.ShowsNudge(rvEntry with { SnoozeCount = 3 }, TaskBin.Later));

        var rvStarted = TaskReminderActions.Start(rvLists, rvEntry, rvNow.AddMinutes(2), rvSelf).Lists;
        var rvBack = TaskReminderActions.Unstart(rvStarted, rvEntry, null, rvNow.AddMinutes(3), rvSelf);
        Check("m6rev/start: a refused Start with no state before leaves it up (it rings again)",
            rvBack.Changed && RvOcc(rvBack.Lists) is { Status: TaskReminderStatus.Up } && TaskReminderQueue.Due(TaskReminderQueue.Entries([RvTask(rvBack.Lists)], TimeZoneInfo.Utc), rvNow.AddMinutes(4)).Count == 1,
            RvOcc(rvBack.Lists)?.Status.ToString() ?? "null");
        var rvSnoozed = TaskReminderActions.Snooze(rvLists, rvEntry, rvNow.AddMinutes(1), rvNow.AddMinutes(1), rvSelf).Lists;
        TaskReminderOccurrence? rvBefore = RvOcc(rvSnoozed);
        TaskReminderEntry rvEntry2 = TaskReminderQueue.Entries([RvTask(rvSnoozed)], TimeZoneInfo.Utc)[0];
        var rvStarted2 = TaskReminderActions.Start(rvSnoozed, rvEntry2, rvNow.AddMinutes(3), rvSelf).Lists;
        var rvBack2 = TaskReminderActions.Unstart(rvStarted2, rvEntry2, rvBefore, rvNow.AddMinutes(4), rvSelf).Lists;
        Check("m6rev/start: a refused Start puts back the snoozed state with its count", RvOcc(rvBack2) == rvBefore && rvBefore is { SnoozeCount: 1 });
        var rvDismissed = TaskReminderActions.Dismiss(rvLists, rvEntry, rvNow.AddMinutes(2), rvSelf).Lists;
        Check("m6rev/start: Unstart leaves a state that isn't Started (another device's dismiss)",
            !TaskReminderActions.Unstart(rvDismissed, rvEntry, null, rvNow.AddMinutes(3), rvSelf).Changed);
    }
}
