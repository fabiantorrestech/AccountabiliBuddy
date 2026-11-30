using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.AppChecks.Goals.GoalsWorld;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// Round 2 R4 T1: the goals model and maths (Core): focus attribution, day values and statuses, pausing, streaks and the 14-day strip, what it
/// takes, lowering, back-fill, periods, age, the weekly review, heatmap steps, status per kind, the sources, then the heatmap grid, reminder times,
/// nudge and Adjust numbers. The parity cases for the phone are recorded through <see cref="GoalFixtures"/> beside the checks.
/// </summary>
internal static class GoalMathsChecks
{
    public static void Run()
    {
        FocusAttribution();
        DayValuesAndStatuses();
        Pausing();
        StreaksAndFourteenDayStrip();
        WhatItTakesAndRounding();
        Lowering();
        BackFill();
        WeekStartAndPeriods();
        Age();
        WeeklyReviewSuggestions();
        HeatmapSteps();
        StatusPerKind();
        ReviewFixes();
        SourcesAndJsonShape();
        HeatmapGridAndFit();
        ReminderTimesNudgeAndAdjust();
        PhoneReminderAndReviewParity();
    }

    private static void Check(string name, bool condition, string? detail = null) => Report(name, condition, detail);

    private static void Eq<T>(string name, T actual, T expected)
    {
        Check(name, EqualityComparer<T>.Default.Equals(actual, expected), $"got {actual}, expected {expected}");
    }

    private static GoalDayState DayOf(Goal goal, GoalSourceData data, DateOnly day, DateOnly? today = null) => GoalCounting.Day(goal, data, day, today ?? Today);

    private static void Snap(string file, string name, Goal goal, IReadOnlyList<IReadOnlyList<SyncSession>> devices, IReadOnlyList<GoalEntry>? entries,
        DateOnly? today = null, GoalWeekStart weekStart = GoalWeekStart.Sunday, bool tags = true, DateOnly? from = null)
    {
        DateOnly day = today ?? Today;
        GoalSourceData data = Data(devices, entries, tags);
        GoalFixtures.Add(file, "AccountabiliBuddy.Core.Goals (GoalCounting, GoalStatus, GoalStreak, GoalStrip14, GoalAge, GoalHeat, GoalWhatItTakes, GoalReviewSuggestion)", name,
            GoalFixtures.Input(goal, devices, entries, day, weekStart, tags),
            GoalFixtures.Snapshot(goal, data, day, weekStart, from ?? day.AddDays(-13)));
    }

    private static GoalTarget Daily(double amount, GoalUnit unit = GoalUnit.Minutes, GoalDirection direction = GoalDirection.AtLeast) => new(GoalPeriod.Day, amount, unit, direction);

    private static GoalTarget HabitDaily() => new(GoalPeriod.Day, 1, GoalUnit.YesNo);

    // ---------- A. Focus attribution (plan 3b 5) ----------
    private static void FocusAttribution()
    {
        Goal spanish = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 501, name: "Spanish");
        Goal deep = G(GoalKind.Time, Daily(120), [Rule(GoalSourceType.FocusAll)], D(10, 1), builtIn: true, id: 502, name: "Deep work");
        IReadOnlyList<SyncSession> pc = [S(Today, 9, 0, 9, 30, Spanish()), S(Today, 10, 0, 10, 45, [Task("Mail", "Work")])];
        GoalSourceData data = Data([pc]);
        Eq("attribution/label: only sessions with a Spanish task count", DayOf(spanish, data, Today).Minutes, 30.0);
        Eq("attribution/all focus: Deep work counts every session", DayOf(deep, data, Today).Minutes, 75.0);
        Snap("attribution", "label goal: one labelled session of two", spanish, [pc], null);
        Snap("attribution", "deep work: all focus", deep, [pc], null);

        Goal both = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish"), Rule(GoalSourceType.FocusTag, tag: "VERBS")], D(10, 1), id: 503);
        Eq("attribution/a minute counts once per goal (label + tag rules both match)", DayOf(both, data, Today).Minutes, 30.0);
        Snap("attribution", "label and tag rules on the same session count once", both, [pc], null);
        Check("attribution/the same minute counts for two goals (Spanish and Deep work)", DayOf(spanish, data, Today).Minutes == 30 && DayOf(deep, data, Today).Minutes == 75);

        IReadOnlyList<SyncSession> pc2 = [S(Today, 9, 0, 10, 0, Spanish())];
        IReadOnlyList<SyncSession> phone = [S(Today, 9, 30, 10, 30, Spanish(), profile: "Phone focus")];
        GoalSourceData twoDevices = Data([pc2, phone]);
        Eq("attribution/overlapping devices count once (9:00-10:00 + 9:30-10:30 = 90)", DayOf(spanish, twoDevices, Today).Minutes, 90.0);
        Snap("attribution", "two devices overlapping", spanish, [pc2, phone], null);

        Guid category = Id(77);
        Goal withCalendar = G(GoalKind.Time, Daily(60), [Rule(GoalSourceType.FocusLabel, label: "Spanish"), Rule(GoalSourceType.CalendarCategory, calendar: category)], D(10, 1), id: 504);
        var calendar = new Dictionary<Guid, IReadOnlyList<LocalWindow>> { [category] = [new LocalWindow(Today.ToDateTime(new TimeOnly(9, 30)), Today.ToDateTime(new TimeOnly(10, 30)))] };
        GoalSourceData calendarData = Data([pc2], null, true, calendar);
        Eq("attribution/calendar time overlapping focus counts once (90)", DayOf(withCalendar, calendarData, Today).Minutes, 90.0);
        Check("attribution/calendar time never reaches a focus-only goal", DayOf(spanish, calendarData, Today).Minutes == 60);

        IReadOnlyList<SyncSession> half = [S(Today, 9, 0, 9, 30, Spanish())];
        List<GoalEntry> handTime = [E(spanish, Today, 30, time: new TimeOnly(9, 15)), E(spanish, Today, 10)];
        GoalDayState handDay = DayOf(spanish, Data([half], handTime), Today);
        Eq("attribution/hand time with a start overlapping focus counts once, untimed adds (45 + 10)", handDay.Minutes, 55.0);
        Check("attribution/hand time marks the day as by hand", handDay.ByHand && handDay.Sources.Contains(GoalSourceType.Hand));
        Snap("attribution", "hand time overlapping focus", spanish, [half], handTime);

        IReadOnlyList<SyncSession> pieces =
        [
            S(Today, 9, 0, 9, 30, Spanish()),
            S(Today, 9, 40, 10, 0),
            S(Today, 12, 30, 13, 0),
        ];
        GoalSourceData pieceData = Data([pieces]);
        Eq("attribution/pieces: a checklist-less piece within an hour continues the session (30 + 20)", DayOf(spanish, pieceData, Today).Minutes, 50.0);
        Eq("attribution/pieces: deep work counts every piece (80)", DayOf(deep, pieceData, Today).Minutes, 80.0);
        Snap("attribution", "pieces joined within the gap, not after 2.5 hours", spanish, [pieces], null);

        IReadOnlyList<SyncSession> offPieces = [S(Today, 8, 0, 8, 30, Spanish()), S(Today, 12, 0, 12, 30, off: 200)];
        Eq("attribution/pieces: a piece after the PC was off continues the session however long the gap (60)", DayOf(spanish, Data([offPieces]), Today).Minutes, 60.0);
        Snap("attribution", "piece after the PC was off", spanish, [offPieces], null);

        IReadOnlyList<SyncSession> otherProfile = [S(Today, 9, 0, 9, 30, Spanish()), S(Today, 9, 35, 9, 50, profile: "Other")];
        Eq("attribution/pieces: another profile is another session (30)", DayOf(spanish, Data([otherProfile]), Today).Minutes, 30.0);
        Snap("attribution", "another profile is not joined", spanish, [otherProfile], null);

        var devicesApart = new List<IReadOnlyList<SyncSession>> { new[] { S(Today, 9, 0, 9, 30, Spanish()) }, new[] { S(Today, 9, 40, 10, 0) } };
        Eq("attribution/pieces are never joined across devices (30)", DayOf(spanish, Data(devicesApart), Today).Minutes, 30.0);

        IReadOnlyList<SyncSession> added = [S(Today, 14, 0, 15, 0, added: true)];
        Eq("attribution/a session added by hand counts toward goals (Deep work 60)", DayOf(deep, Data([added]), Today).Minutes, 60.0);
        // That the guards leave it out is checked on the real DeepWorkService in AppChecks (r4fix/guard).
        Snap("attribution", "hand-added session counts for goals", deep, [added], null);

        Goal tagGoal = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusTag, tag: "verbs")], D(10, 1), id: 505);
        Eq("attribution/tag rule counts where tags are available (30)", DayOf(tagGoal, data, Today).Minutes, 30.0);
        Eq("attribution/tag rule counts nothing where tags are not (the phone until ADR 79)", DayOf(tagGoal, Data([pc], null, false), Today).Minutes, 0.0);
        Snap("attribution", "tag rule, tags available", tagGoal, [pc], null);
        Snap("attribution", "tag rule, tags not available", tagGoal, [pc], null, tags: false);

        IReadOnlyList<SyncSession> byName = [S(Today, 9, 0, 9, 20, [new SessionTask(NextId(), "Old phone task", null, [], Category: "spanish")])];
        Eq("attribution/a task labelled by name only matches the label's id (case-insensitive)", DayOf(spanish, Data([byName]), Today).Minutes, 20.0);
        Snap("attribution", "label by name only", spanish, [byName], null);

        Goal off = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish", automatic: false)], D(10, 1), id: 506);
        Eq("attribution/a switched-off source counts nothing", DayOf(off, data, Today).Minutes, 0.0);

        // This PC's own records: the guards' rule for counted focus, reused (no away, no planning).
        DateOnly day = D(11, 10);
        var record = new SessionRecord(At(day, 9), SessionMode.Manual, null, At(day, 10), SessionEventKind.Ended, null,
            Away: [new AwayStretch(At(day, 9), At(day, 9, 5), AwayKind.Planning), new AwayStretch(At(day, 9, 20), At(day, 9, 30), AwayKind.Break)]);
        var addedRecord = new SessionRecord(At(day, 11), SessionMode.Added, null, At(day, 11, 30), SessionEventKind.Ended, null);
        var scheduled = new SessionRecord(At(day, 13), SessionMode.Scheduled, null, At(day, 14), SessionEventKind.Ended, null);
        IReadOnlyList<SessionRecord> records = [scheduled, addedRecord, record];
        IReadOnlyList<GoalFocusSession> local = GoalFocusAttribution.FromRecords(records, start => start == record.StartedAt ? Spanish() : null, _ => false, false, Now, Zone);
        var localData = new GoalSourceData(local, [], Zone);
        Eq("attribution/PC records: planning and a break are not focus (45)", DayOf(spanish, localData, day).Minutes, 45.0);
        Eq("attribution/PC records: deep work = the day bar's rule incl. the added session, no scheduled block (75)", DayOf(deep, localData, day).Minutes, 75.0);
        double deepWorkTotal = DeepWork.Days(records, [], _ => false, false, day, day, Now, Zone)[0].Focused.TotalMinutes;
        Eq("attribution/PC records: the same total as DeepWork (the Deep work card)", DayOf(deep, localData, day).Minutes, deepWorkTotal);
        Eq("attribution/PC records: an omitted session counts nowhere", DayOf(deep, new GoalSourceData(GoalFocusAttribution.FromRecords(records, _ => null, start => start == record.StartedAt, false, Now, Zone), [], Zone), day).Minutes, 30.0);
    }

    // ---------- B. Day values and statuses ----------
    private static void DayValuesAndStatuses()
    {
        Goal timeGoal = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 510);
        IReadOnlyList<SyncSession> week =
        [
            S(D(11, 8), 9, 0, 9, 20, Spanish()),
            S(D(11, 9), 9, 0, 9, 6, Spanish()),
            S(Today, 9, 0, 9, 8, Spanish()),
        ];
        GoalSourceData data = Data([week]);
        GoalDayState hit = DayOf(timeGoal, data, D(11, 8));
        Check("days/time: 20 of 15 = Counted · ticked itself", hit.Hit && hit.Status == GoalDayStatus.CountedTickedItself && hit.Value == 20);
        GoalDayState under = DayOf(timeGoal, data, D(11, 9));
        Check("days/time: 6 of 15 = Not counted · 9 short", under.Status == GoalDayStatus.NotCounted && under.Short == 9, $"{under.Status} {under.Short}");
        Eq("days/time: nothing on a past day = Missed", DayOf(timeGoal, data, D(11, 10)).Status, GoalDayStatus.Missed);
        GoalDayState todayState = DayOf(timeGoal, data, Today);
        Check("days/time: today 8 of 15 = In progress · 7 to go", todayState.Status == GoalDayStatus.InProgress && todayState.Short == 7);
        Eq("days/time: tomorrow is not due", DayOf(timeGoal, data, D(11, 12)).Status, GoalDayStatus.NotDue);
        Eq("days/time: before the goal existed is not due", DayOf(timeGoal, data, D(9, 30)).Status, GoalDayStatus.NotDue);
        Snap("days", "daily time goal: hit, short, missed, in progress", timeGoal, [week], null);

        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 15), Rule(GoalSourceType.Hand)], D(10, 1), id: 511);
        IReadOnlyList<SyncSession> habitWeek =
        [
            S(D(11, 7), 9, 0, 9, 6, Spanish()),
            S(D(11, 8), 9, 0, 9, 16, Spanish()),
            S(D(11, 10), 9, 0, 9, 20, Spanish()),
            S(Today, 9, 0, 9, 8, Spanish()),
        ];
        List<GoalEntry> habitEntries =
        [
            E(habit, D(11, 9), 1),
            E(habit, D(11, 10), 1, edited: At(D(11, 10), 9)),
            E(habit, D(11, 10), 0, edited: At(D(11, 10), 22)),
        ];
        GoalSourceData habitData = Data([habitWeek], habitEntries);
        Eq("days/habit: 16 min reaches the 15-min threshold = ticked itself", DayOf(habit, habitData, D(11, 8)).Status, GoalDayStatus.CountedTickedItself);
        GoalDayState handTick = DayOf(habit, habitData, D(11, 9));
        Check("days/habit: a hand tick = Counted", handTick.Hit && handTick.Status == GoalDayStatus.Counted && handTick.ByHand);
        GoalDayState unticked = DayOf(habit, habitData, D(11, 10));
        Check("days/habit: the latest hand entry (an untick) wins over 20 min of focus", !unticked.Hit && unticked.Status == GoalDayStatus.Missed, $"{unticked.Status}");
        GoalDayState shortHabit = DayOf(habit, habitData, D(11, 7));
        Check("days/habit: 6 of 15 min = Not counted · 9 short", shortHabit.Status == GoalDayStatus.NotCounted && shortHabit.Short == 9);
        GoalDayState habitToday = DayOf(habit, habitData, Today);
        Check("days/habit: today 8 of 15 = In progress · 7 to go", habitToday.Status == GoalDayStatus.InProgress && habitToday.Short == 7 && habitToday.Minutes == 8);
        Snap("days", "daily habit: ticks itself, hand tick, untick wins, short", habit, [habitWeek], habitEntries);

        Goal weight = G(GoalKind.Amount, new GoalTarget(GoalPeriod.Day, null, GoalUnit.Lb, GoalDirection.Reach, 175, D(1, 31, 2027)),
            [Rule(GoalSourceType.HealthWeight), Rule(GoalSourceType.Hand)], D(10, 1), id: 512);
        List<GoalEntry> weights =
        [
            E(weight, D(11, 10), 182.4, GoalEntrySource.HealthConnect, new TimeOnly(7, 12), At(D(11, 10), 7, 13)),
            E(weight, D(11, 10), 182.0, GoalEntrySource.Hand, new TimeOnly(9, 0), At(D(11, 10), 9, 0)),
            E(weight, D(11, 10), 182.6, GoalEntrySource.HealthConnect, new TimeOnly(10, 0), At(D(11, 10), 23, 0)),
            E(weight, D(11, 9), 183.0, GoalEntrySource.HealthConnect, new TimeOnly(8, 0), At(D(11, 9), 8, 1)),
            E(weight, D(11, 9), 182.8, GoalEntrySource.HealthConnect, new TimeOnly(6, 30), At(D(11, 9), 9, 0)),
            E(weight, D(11, 8), 183.5, GoalEntrySource.Hand, null, At(D(11, 8), 8)),
            E(weight, D(11, 8), 183.2, GoalEntrySource.Hand, null, At(D(11, 8), 20)),
            E(weight, D(11, 7), 999, GoalEntrySource.ScreenTime, new TimeOnly(8, 0), At(D(11, 7), 8)),
        ];
        GoalSourceData weightData = Data([], weights);
        Eq("days/amount: a hand edit wins over earlier and later readings (182.0)", DayOf(weight, weightData, D(11, 10)).Value, 182.0);
        Eq("days/amount: without a hand edit, the day's first reading (6:30, 182.8)", DayOf(weight, weightData, D(11, 9)).Value, 182.8);
        Eq("days/amount: the latest of two hand edits (183.2)", DayOf(weight, weightData, D(11, 8)).Value, 183.2);
        Check("days/amount: a reading from a source the goal doesn't have is ignored", !DayOf(weight, weightData, D(11, 7)).HasValue);
        Check("days/amount: reach down (first value 183.2, target 175)", GoalCounting.ReachesDown(weight, weightData));
        Snap("days", "amount: hand edit wins, else first reading", weight, [], weights);

        Goal screen = G(GoalKind.Time, Daily(30, direction: GoalDirection.AtMost), [new GoalSourceRule(NextId(), GoalSourceType.ScreenTime, App: "Instagram", ScreenDirection: GoalDirection.AtMost)], D(10, 1), id: 513);
        List<GoalEntry> screenEntries =
        [
            E(screen, D(11, 8), 20, GoalEntrySource.ScreenTime, edited: At(D(11, 8), 23)),
            E(screen, D(11, 9), 45, GoalEntrySource.ScreenTime, edited: At(D(11, 9), 23)),
            E(screen, D(11, 10), 20, GoalEntrySource.ScreenTime, edited: At(D(11, 10), 12)),
            E(screen, D(11, 10), 25, GoalEntrySource.ScreenTime, edited: At(D(11, 10), 23)),
            E(screen, Today, 20, GoalEntrySource.ScreenTime, edited: At(Today, 12)),
        ];
        GoalSourceData screenData = Data([], screenEntries);
        Eq("days/at most: 20 of at most 30 = ticked itself", DayOf(screen, screenData, D(11, 8)).Status, GoalDayStatus.CountedTickedItself);
        GoalDayState overCap = DayOf(screen, screenData, D(11, 9));
        Check("days/at most: 45 = Not counted · 15 over", overCap.Status == GoalDayStatus.NotCounted && overCap.Short == 15);
        Eq("days/at most: the latest derived day value of a reading source (25)", DayOf(screen, screenData, D(11, 10)).Value, 25.0);
        GoalDayState capToday = DayOf(screen, screenData, Today);
        Check("days/at most: today under the cap is in progress, not hit yet", capToday.Status == GoalDayStatus.InProgress && !capToday.Hit);
        Snap("days", "at most: screen time", screen, [], screenEntries);
    }

    // ---------- C. Pausing ----------
    private static void Pausing()
    {
        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], D(9, 1),
            pauses: [new GoalPauseStretch(D(10, 20), D(11, 3))], id: 520);
        var ticks = new List<GoalEntry>();
        foreach (DateOnly day in Range(D(10, 10), D(11, 10)))
        {
            ticks.Add(E(habit, day, 1));
        }

        ticks.RemoveAll(entry => entry.Day > D(10, 20) && entry.Day < D(11, 3) && entry.Day != D(10, 25));
        GoalSourceData data = Data([], ticks);
        GoalDayState pausedDay = DayOf(habit, data, D(10, 25));
        Check("pause/a ticked day inside the stretch is Paused, not hit", pausedDay.Status == GoalDayStatus.Paused && !pausedDay.Hit);
        Eq("pause/an empty day inside the stretch is Paused, not missed", DayOf(habit, data, D(10, 28)).Status, GoalDayStatus.Paused);
        Eq("pause/the day it resumed counts again", DayOf(habit, data, D(11, 3)).Status, GoalDayStatus.Counted);
        Eq("pause/the streak skips the stretch (8 after + 10 before = 18)", GoalStreak.Count(habit, data, Today, GoalWeekStart.Sunday), 18);
        GoalAge age = GoalAge.For(habit, Today, Zone);
        Check("pause/age leaves paused days out (71 - 14 = 57 days = 8 weeks)", age.Days == 57 && age.PausedDays == 14 && age.Short == "8 weeks", $"{age.Days} {age.PausedDays} {age.Short}");
        Eq("pause/age tooltip adds the paused days", age.Tooltip, "Since Tue 9/1/2026 · 57 days (8 weeks) · paused 14 days");
        Snap("pause", "daily habit with a past pause", habit, [], ticks, from: D(10, 15));

        Goal pausedNow = habit with { Id = Id(521), Pauses = [new GoalPauseStretch(D(11, 10))] };
        Eq("pause/a goal paused today is Paused (out of the This week counts)", GoalStatus.ThisPeriod(pausedNow, Data([], []), Today, GoalWeekStart.Sunday), GoalPeriodStatus.Paused);
        Snap("pause", "paused today", pausedNow, [], [], from: D(11, 1));

        Goal weekly = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(10, 1),
            pauses: [new GoalPauseStretch(D(11, 8), D(11, 13))], id: 522);
        GoalPeriodResult partly = GoalStatus.Period(weekly, Data([], []), GoalPeriods.WeekOf(Today, GoalWeekStart.Sunday), Today);
        Check("pause/a partly paused week asks for fewer days (2 live days → 2, not 3)", partly.Required == 2 && partly.AliveDays == 2, $"{partly.Required} {partly.AliveDays}");
        Snap("pause", "3 of 7 with most of the week paused", weekly, [], [], from: D(11, 1));
    }

    // ---------- D. Streaks and the 14-day strip ----------
    private static void StreaksAndFourteenDayStrip()
    {
        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], D(10, 1), id: 530);
        List<GoalEntry> ticks = Range(D(10, 30), D(11, 10)).Select(day => E(habit, day, 1)).ToList();
        GoalSourceData data = Data([], ticks);
        Eq("streak/12 days up to yesterday, today not hit yet = 12", GoalStreak.Count(habit, data, Today, GoalWeekStart.Sunday), 12);
        IReadOnlyList<GoalStripCell> strip = GoalStrip14.For(habit, data, Today);
        Check("strip/14 cells, today last with the accent outline", strip.Count == 14 && strip[^1].IsToday && strip[^1].Kind == GoalStripCellKind.Today);
        Eq("strip/the day before the streak is hollow (missed)", strip[0].Kind, GoalStripCellKind.Missed);
        Eq("strip/= streak: 12 solid cells before today", SolidBeforeToday(strip), 12);
        Snap("streak", "12-day streak, today open", habit, [], ticks);

        List<GoalEntry> withToday = [.. ticks, E(habit, Today, 1)];
        GoalSourceData todayData = Data([], withToday);
        Eq("streak/today counts once hit = 13", GoalStreak.Count(habit, todayData, Today, GoalWeekStart.Sunday), 13);
        IReadOnlyList<GoalStripCell> stripToday = GoalStrip14.For(habit, todayData, Today);
        Check("strip/today hit is solid with the outline", stripToday[^1].Kind == GoalStripCellKind.Hit && stripToday[^1].IsToday);
        Snap("streak", "12-day streak, today hit", habit, [], withToday);

        Goal paused = habit with { Id = Id(531), Pauses = [new GoalPauseStretch(D(11, 3), D(11, 6))] };
        List<GoalEntry> pausedTicks = ticks.Where(entry => entry.Day < D(11, 3) || entry.Day >= D(11, 6)).Select(entry => entry with { GoalId = paused.Id }).ToList();
        GoalSourceData pausedData = Data([], pausedTicks);
        int pausedStreak = GoalStreak.Count(paused, pausedData, Today, GoalWeekStart.Sunday);
        Eq("streak/a pause inside the streak is skipped (12 - 3 paused = 9)", pausedStreak, 9);
        Eq("strip/= streak with paused cells skipped", SolidBeforeToday(GoalStrip14.For(paused, pausedData, Today)), pausedStreak);
        Snap("streak", "streak across a pause", paused, [], pausedTicks);

        Goal partial = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 532);
        IReadOnlyList<SyncSession> sessions = [S(D(11, 9), 9, 0, 9, 5, Spanish()), S(D(11, 10), 9, 0, 9, 20, Spanish()), S(Today, 9, 0, 9, 8, Spanish())];
        IReadOnlyList<GoalStripCell> partialStrip = GoalStrip14.For(partial, Data([sessions]), Today);
        Check("strip/some time under the target is a faint fill", partialStrip[^3].Kind == GoalStripCellKind.Partial);
        Check("strip/today fills from the bottom (8 of 15)", Math.Abs(partialStrip[^1].Progress - (8.0 / 15)) < 1e-9);
        Snap("streak", "strip partial and today's fill", partial, [sessions], null);

        Goal weekly = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(10, 1), id: 533);
        DateOnly[] tickDays = [D(10, 13), D(10, 18), D(10, 20), D(10, 22), D(10, 26), D(10, 27), D(10, 30), D(11, 1), D(11, 2), D(11, 4), D(11, 6), D(11, 9)];
        List<GoalEntry> weeklyTicks = tickDays.Select(day => E(weekly, day, 1)).ToList();
        Eq("streak/3 of 7: three met weeks, the current one not yet = 3", GoalStreak.Count(weekly, Data([], weeklyTicks), Today, GoalWeekStart.Sunday), 3);
        Snap("streak", "3 of 7 weekly streak", weekly, [], weeklyTicks, from: D(10, 11));
    }

    // ---------- E. What it takes (5.6) and rounding ----------
    private static void WhatItTakesAndRounding()
    {
        List<GoalEntry> Book(Goal goal) => [.. Range(D(10, 14), D(11, 10)).Select(day => E(goal, day, 40)), E(goal, Today, 80)];
        GoalTarget BookTarget(double target, DateOnly? date, double daily = 60) => new(GoalPeriod.Day, daily, GoalUnit.Minutes, GoalDirection.AtLeast, target, date);
        Goal Make(int id, GoalTarget target) => G(GoalKind.Time, target, [Rule(GoalSourceType.Hand)], D(10, 1), id: id);

        Goal needsMore = Make(540, BookTarget(9000, D(1, 31, 2027)));
        List<GoalEntry> needsEntries = Book(needsMore);
        GoalWhatItTakes? more = GoalWhatItTakes.For(needsMore, Data([], needsEntries), Today);
        Check("what it takes/behind: remaining 7800 over 82 days (today included)", more is { Verdict: GoalWhatItTakesVerdict.NeedsMore, Remaining: 7800, DaysLeft: 82 }, more?.ToString());
        Check("what it takes/behind: each day 95.1 → 100 (5-min steps over an hour), each week → 11h 10m",
            more is not null && GoalWhatItTakes.FriendlyMinutes(more.EachDay!.Value) == 100 && GoalWhatItTakes.MinutesText(GoalWhatItTakes.FriendlyMinutes(more.EachWeek!.Value)) == "11h 10m",
            more is null ? null : $"{more.EachDay} {more.EachWeek}");
        Check("what it takes/behind: amber, 35.1 more a day (→ 36 min) and 4h 10m more a week",
            more is not null && GoalWhatItTakes.FriendlyMinutes(more.MorePerDay!.Value) == 36 && GoalWhatItTakes.MinutesText(GoalWhatItTakes.FriendlyMinutes(more.MorePerWeek!.Value)) == "4h 10m",
            more is null ? null : $"{more.MorePerDay} {more.MorePerWeek}");
        Check("what it takes/pace = the trailing 4 weeks (40 a day)", more?.PacePerDay is double pace && Math.Abs(pace - 40) < 1e-9);
        Snap("what-it-takes", "behind: needs more", needsMore, [], needsEntries);

        Goal covered = Make(541, BookTarget(3000, D(1, 31, 2027)));
        List<GoalEntry> coveredEntries = Book(covered);
        GoalWhatItTakes? cover = GoalWhatItTakes.For(covered, Data([], coveredEntries), Today);
        Check("what it takes/green when the daily goal covers it (60 ≥ 21.95)", cover is { Verdict: GoalWhatItTakesVerdict.Covered, MorePerDay: null });
        GoalTargetProgress? tile = GoalStatus.Target(covered, Data([], coveredEntries), Today);
        Check("target tile: 1200 of 3000, pace line 3000 × 42/123, On track",
            tile is { Current: 1200, Status: GoalPeriodStatus.OnTrack } && Math.Abs(tile.ExpectedToday!.Value - (3000.0 * 42 / 123)) < 1e-9, tile?.ToString());
        Snap("what-it-takes", "covered by the daily goal", covered, [], coveredEntries);

        Goal met = Make(542, BookTarget(1000, D(1, 31, 2027)));
        List<GoalEntry> metEntries = Book(met);
        Eq("what it takes/target met", GoalWhatItTakes.For(met, Data([], metEntries), Today)?.Verdict, GoalWhatItTakesVerdict.Met);
        Snap("what-it-takes", "target met", met, [], metEntries);

        Goal noDate = Make(543, BookTarget(3000, null));
        List<GoalEntry> noDateEntries = Book(noDate);
        GoalWhatItTakes? undated = GoalWhatItTakes.For(noDate, Data([], noDateEntries), Today);
        Check("what it takes/no date: remaining and projected finish at pace (1800 ÷ 40 = 45 days → 12/26)",
            undated is { Verdict: GoalWhatItTakesVerdict.NoDate, Remaining: 1800, EachDay: null } && undated.ProjectedFinish == D(12, 26), undated?.ToString());
        Snap("what-it-takes", "no date", noDate, [], noDateEntries);

        Goal past = Make(544, BookTarget(3000, D(11, 1)));
        List<GoalEntry> pastEntries = Book(past);
        GoalWhatItTakes? passed2 = GoalWhatItTakes.For(past, Data([], pastEntries), Today);
        Check("what it takes/the date has passed", passed2 is { Verdict: GoalWhatItTakesVerdict.DatePassed, DaysLeft: null });
        Eq("target tile: a past date not met reads Behind", GoalStatus.Target(past, Data([], pastEntries), Today)?.Status, GoalPeriodStatus.Behind);
        Snap("what-it-takes", "the date has passed", past, [], pastEntries);

        var rounding = new JsonArray();
        foreach ((double minutes, int friendly, string text) in new[]
                 {
                     (0.0, 0, "0 min"), (0.4, 1, "1 min"), (11.2, 12, "12 min"), (12.0, 12, "12 min"), (59.5, 60, "1h"), (60.0, 60, "1h"),
                     (61.0, 65, "1h 5m"), (84.2, 85, "1h 25m"), (85.0, 85, "1h 25m"), (119.0, 120, "2h"), (665.85, 670, "11h 10m"),
                 })
        {
            int got = GoalWhatItTakes.FriendlyMinutes(minutes);
            Check($"rounding/{minutes} min → {text}", got == friendly && GoalWhatItTakes.MinutesText(got) == text, $"{got} {GoalWhatItTakes.MinutesText(got)}");
            GoalFixtures.Add("rounding", "AccountabiliBuddy.Core.Goals.GoalWhatItTakes.FriendlyMinutes + MinutesText", $"{minutes} min",
                new JsonObject { ["minutes"] = minutes }, new JsonObject { ["friendly"] = got, ["text"] = GoalWhatItTakes.MinutesText(got) });
        }

        GoalWhatItTakes computed = GoalWhatItTakes.Compute(100, Today, D(11, 15), 5, 10);
        Check("what it takes/compute: 100 over 5 days = 20 a day, 10 own → 10 more a day, 70 a week", computed is { Verdict: GoalWhatItTakesVerdict.NeedsMore, EachDay: 20, MorePerDay: 10, MorePerWeek: 70 });
    }

    // ---------- F. Lowering (5.7, 5.10) ----------
    private static void Lowering()
    {
        Goal deep = G(GoalKind.Time, Daily(120), [Rule(GoalSourceType.FocusAll)], D(10, 1), builtIn: true, id: 550, name: "Deep work") with
        {
            SecondTarget = new GoalTarget(GoalPeriod.Week, 600, GoalUnit.Minutes),
        };
        Goal other = G(GoalKind.Time, Daily(30), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 551);
        Goal screen = G(GoalKind.Time, Daily(30, direction: GoalDirection.AtMost), [Rule(GoalSourceType.ScreenTime)], D(10, 1), id: 552);
        DateTimeOffset now = At(Today, 14, 4);
        TimeSpan delay = LockSettings.DefaultLooseningDelay;

        void Lowering(string name, Goal goal, GoalTarget target, double? to, bool pb, bool workLeft, GoalChangeOutcome outcome, DateTimeOffset? appliesAt)
        {
            GoalChangeDecision decision = GoalLowering.Decide(goal, target, to, pb, workLeft, now, delay);
            Check($"lowering/{name}", decision.Outcome == outcome && decision.AppliesAt == appliesAt, decision.ToString());
            GoalFixtures.Add("lowering", "AccountabiliBuddy.Core.Goals.GoalLowering.Decide", name,
                new JsonObject
                {
                    ["goalId"] = GoalFixtures.Json(goal.Id), ["builtIn"] = goal.BuiltIn, ["direction"] = GoalFixtures.Json(target.Direction), ["from"] = target.Amount, ["to"] = to,
                    ["productaBuddy"] = pb, ["lowerWaitsNow"] = workLeft, ["now"] = GoalFixtures.Json(now), ["delayMinutes"] = delay.TotalMinutes,
                },
                new JsonObject { ["outcome"] = GoalFixtures.Json(decision.Outcome), ["appliesAt"] = GoalFixtures.Json(decision.AppliesAt), ["madeInProductaBuddy"] = decision.MadeInProductaBuddy });
        }

        Lowering("Deep work daily 2h → 1h 30m outside PB waits 10 min", deep, deep.Target, 90, false, false, GoalChangeOutcome.Wait, now + delay);
        Lowering("Deep work weekly 10h → 8h outside PB waits", deep, deep.SecondTarget!, 480, false, false, GoalChangeOutcome.Wait, now + delay);
        Lowering("Track time only (no target) is a lowering: waits", deep, deep.Target, null, false, false, GoalChangeOutcome.Wait, now + delay);
        Lowering("raising Deep work applies at once", deep, deep.Target, 150, false, true, GoalChangeOutcome.ApplyNow, null);
        Lowering("adding a weekly target applies at once", deep, new GoalTarget(GoalPeriod.Week, null, GoalUnit.Minutes), 600, false, false, GoalChangeOutcome.ApplyNow, null);
        Lowering("PB: lowering Deep work applies at once", deep, deep.Target, 90, true, false, GoalChangeOutcome.ApplyNow, null);
        Lowering("PB: the existing work-hours rule still holds a lowering", deep, deep.Target, 90, true, true, GoalChangeOutcome.Wait, now);
        Lowering("another goal's lowering applies at once (it feeds no guard)", other, other.Target, 15, false, true, GoalChangeOutcome.ApplyNow, null);
        Lowering("the same amount changes nothing", deep, deep.Target, 120, false, false, GoalChangeOutcome.Unchanged, null);
        Goal deepNoFlag = deep with { Id = Goal.DeepWorkId, BuiltIn = false };
        Lowering("Deep work by its fixed id (flag lost) still waits", deepNoFlag, deepNoFlag.Target, 90, false, false, GoalChangeOutcome.Wait, now + delay);
        Check("lowering/Deep work by its fixed id can't be paused or deleted", !GoalLowering.CanPauseOrDelete(deepNoFlag));
        Check("lowering/a PB wait is marked as made in PB; an AB wait isn't",
            GoalLowering.Decide(deep, deep.Target, 90, true, true, now, delay).Pending(90) is { MadeInProductaBuddy: true }
            && GoalLowering.Decide(deep, deep.Target, 90, false, false, now, delay).Pending(90) is { MadeInProductaBuddy: false });
        Check("lowering/raising an at-most cap is looser", GoalLowering.IsLooser(GoalDirection.AtMost, 30, 45) && !GoalLowering.IsLooser(GoalDirection.AtMost, 30, 20));
        Check("lowering/an at-most goal's raised cap still applies at once (not built in)", GoalLowering.Decide(screen, screen.Target, 45, false, false, now, delay).Outcome == GoalChangeOutcome.ApplyNow);

        var pending = new GoalPendingChange(90, now + delay);
        void CanApply(string name, DateTimeOffset at, bool session, bool pb, bool workLeft, bool expected, GoalPendingChange? waiting = null)
        {
            GoalPendingChange change = waiting ?? pending;
            bool got = GoalLowering.CanApply(change, at, session, pb, workLeft);
            Check($"lowering/{name}", got == expected);
            GoalFixtures.Add("lowering-apply", "AccountabiliBuddy.Core.Goals.GoalLowering.CanApply", name,
                new JsonObject
                {
                    ["appliesAt"] = GoalFixtures.Json(change.AppliesAt), ["madeInProductaBuddy"] = change.MadeInProductaBuddy, ["now"] = GoalFixtures.Json(at),
                    ["sessionRunning"] = session, ["productaBuddy"] = pb, ["lowerWaitsNow"] = workLeft,
                },
                got);
        }

        var pbPending = new GoalPendingChange(90, now, MadeInProductaBuddy: true);
        CanApply("PB: a PB-made wait applies once the work-hours rule clears", now, false, true, false, true, pbPending);
        CanApply("AB: a PB-made wait never applies before its wait restarts (a switch made while closed)", now + TimeSpan.FromHours(5), false, false, false, false, pbPending);
        GoalPendingChange restarted = GoalLowering.IntoAccountabiliBuddy(pbPending, now + TimeSpan.FromHours(5), delay);
        Check("lowering/into AB a PB-made wait restarts the full delay and becomes an AB wait",
            restarted is { MadeInProductaBuddy: false } && restarted.AppliesAt == now + TimeSpan.FromHours(5) + delay);
        CanApply("AB: the restarted wait applies after the delay", now + TimeSpan.FromHours(5) + delay, false, false, false, true, restarted);
        Check("lowering/an AB wait keeps its time into AB (never moved)", GoalLowering.IntoAccountabiliBuddy(pending, now + TimeSpan.FromHours(1), delay) == pending);

        CanApply("not before its time", now + TimeSpan.FromMinutes(5), false, false, false, false);
        CanApply("applies after the delay with no session", now + delay, false, false, false, true);
        CanApply("never during a session outside PB", now + TimeSpan.FromHours(1), true, false, false, false);
        CanApply("PB: a session doesn't hold it", now + TimeSpan.FromHours(1), true, true, false, true);
        CanApply("work left today holds it", now + TimeSpan.FromHours(1), false, false, true, false);
        Check("lowering/Deep work can't be paused or deleted; other goals can", !GoalLowering.CanPauseOrDelete(deep) && GoalLowering.CanPauseOrDelete(other));
        Check("lowering/a wait gives the pending change", GoalLowering.Decide(deep, deep.Target, 90, false, false, now, delay).Pending(90) is { Amount: 90 } p && p.AppliesAt == now + delay);
    }

    // ---------- G. Back-fill ----------
    private static void BackFill()
    {
        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], D(10, 1), id: 560);
        List<GoalEntry> before = [E(habit, D(11, 8), 1), E(habit, D(11, 10), 1)];
        GoalSourceData beforeData = Data([], before);
        Eq("back-fill/before: a missed Monday makes this week Behind", GoalStatus.ThisPeriod(habit, beforeData, Today, GoalWeekStart.Sunday), GoalPeriodStatus.Behind);
        Eq("back-fill/before: streak 1", GoalStreak.Count(habit, beforeData, Today, GoalWeekStart.Sunday), 1);
        Snap("back-fill", "before the back-fill", habit, [], before);

        List<GoalEntry> after = [.. before, E(habit, D(11, 9), 1, edited: At(Today, 10))];
        GoalSourceData afterData = Data([], after);
        GoalDayState filled = DayOf(habit, afterData, D(11, 9));
        Check("back-fill/the day reads Counted and back-filled", filled.Status == GoalDayStatus.Counted && filled.BackFilled);
        Eq("back-fill/after: this week is On track", GoalStatus.ThisPeriod(habit, afterData, Today, GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
        Eq("back-fill/after: the streak rejoins (3)", GoalStreak.Count(habit, afterData, Today, GoalWeekStart.Sunday), 3);
        Snap("back-fill", "after the back-fill", habit, [], after);

        // Guards never read goal values: checked on the real DeepWorkService and the guards' sources in AppChecks (r4t2/guard, r4fix/guard).
        IReadOnlyList<SyncSession> addedPast = [S(D(11, 9), 14, 0, 15, 0, added: true)];
        Goal deep = G(GoalKind.Time, Daily(120), [Rule(GoalSourceType.FocusAll)], D(10, 1), builtIn: true, id: 561);
        Eq("back-fill/a past session added by hand in History counts for Deep work (60)", DayOf(deep, Data([addedPast]), D(11, 9)).Minutes, 60.0);
    }

    // ---------- H. Week start and periods ----------
    private static void WeekStartAndPeriods()
    {
        Eq("periods/week start Sunday: Wed 11/11 → Sun 11/8", GoalPeriods.WeekStartOf(Today, GoalWeekStart.Sunday), D(11, 8));
        Eq("periods/week start Monday: Wed 11/11 → Mon 11/9", GoalPeriods.WeekStartOf(Today, GoalWeekStart.Monday), D(11, 9));
        Eq("periods/week start Saturday: Wed 11/11 → Sat 11/7", GoalPeriods.WeekStartOf(Today, GoalWeekStart.Saturday), D(11, 7));
        Eq("periods/a Sunday with week start Sunday is its own start", GoalPeriods.WeekStartOf(D(11, 8), GoalWeekStart.Sunday), D(11, 8));
        Eq("periods/two weeks count in pairs from the creation week", GoalPeriods.PeriodOf(GoalPeriod.TwoWeeks, Today, GoalWeekStart.Sunday, D(10, 28)), new GoalPeriodSpan(D(11, 8), D(11, 21)));
        Eq("periods/two weeks: the creation week starts the first pair", GoalPeriods.PeriodOf(GoalPeriod.TwoWeeks, Today, GoalWeekStart.Sunday, D(11, 2)), new GoalPeriodSpan(D(11, 1), D(11, 14)));
        Eq("periods/month is the calendar month", GoalPeriods.PeriodOf(GoalPeriod.Month, Today, GoalWeekStart.Monday, D(10, 28)), new GoalPeriodSpan(D(11, 1), D(11, 30)));
        foreach ((GoalPeriod period, GoalWeekStart start, DateOnly created) in new[]
                 {
                     (GoalPeriod.Day, GoalWeekStart.Sunday, D(10, 1)), (GoalPeriod.Week, GoalWeekStart.Sunday, D(10, 1)), (GoalPeriod.Week, GoalWeekStart.Monday, D(10, 1)),
                     (GoalPeriod.Week, GoalWeekStart.Saturday, D(10, 1)), (GoalPeriod.TwoWeeks, GoalWeekStart.Sunday, D(10, 28)), (GoalPeriod.TwoWeeks, GoalWeekStart.Monday, D(11, 2)),
                     (GoalPeriod.TwoWeeks, GoalWeekStart.Saturday, D(12, 1)), (GoalPeriod.Month, GoalWeekStart.Sunday, D(10, 1)),
                 })
        {
            foreach (DateOnly day in new[] { D(11, 7), D(11, 8), Today, D(11, 14), D(11, 30), D(12, 31) })
            {
                GoalPeriodSpan span = GoalPeriods.PeriodOf(period, day, start, created);
                GoalFixtures.Add("periods", "AccountabiliBuddy.Core.Goals.GoalPeriods.PeriodOf", $"{period} {start} created {created:yyyy-MM-dd} day {day:yyyy-MM-dd}",
                    new JsonObject { ["period"] = GoalFixtures.Json(period), ["weekStart"] = GoalFixtures.Json(start), ["createdOn"] = GoalFixtures.Json(created), ["day"] = GoalFixtures.Json(day) },
                    new JsonObject { ["start"] = GoalFixtures.Json(span.Start), ["end"] = GoalFixtures.Json(span.End) });
            }
        }

        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], D(10, 1), id: 570);
        List<GoalEntry> ticks = [E(habit, D(11, 9), 1), E(habit, D(11, 10), 1), E(habit, D(11, 6), 1)];
        GoalSourceData data = Data([], ticks);
        Eq("week start/Sunday: missed Sun 11/8 → Behind", GoalStatus.ThisPeriod(habit, data, Today, GoalWeekStart.Sunday), GoalPeriodStatus.Behind);
        Eq("week start/Monday: Mon and Tue hit → On track", GoalStatus.ThisPeriod(habit, data, Today, GoalWeekStart.Monday), GoalPeriodStatus.OnTrack);
        Eq("week start/Saturday: Sat and Sun missed → Behind", GoalStatus.ThisPeriod(habit, data, Today, GoalWeekStart.Saturday), GoalPeriodStatus.Behind);
        Eq("week start/missesAllowed 1 lets one miss through (Sunday)", GoalStatus.ThisPeriod(habit with { Target = HabitDaily() with { MissesAllowed = 1 } }, data, Today, GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
        Snap("week-start", "Sunday", habit, [], ticks, weekStart: GoalWeekStart.Sunday);
        Snap("week-start", "Monday", habit, [], ticks, weekStart: GoalWeekStart.Monday);
        Snap("week-start", "Saturday", habit, [], ticks, weekStart: GoalWeekStart.Saturday);
    }

    // ---------- I. Age ----------
    private static void Age()
    {
        void Age(string name, DateOnly created, string shortText, string tooltip)
        {
            Goal goal = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], created, id: 580);
            GoalAge age = GoalAge.For(goal, Today, Zone);
            Check($"age/{name}", age.Short == shortText && age.Tooltip == tooltip, $"{age.Short} | {age.Tooltip}");
            GoalFixtures.Add("age", "AccountabiliBuddy.Core.Goals.GoalAge.For", name,
                new JsonObject { ["zoneOffsetMinutes"] = ZoneOffsetMinutes, ["today"] = GoalFixtures.Json(Today), ["goal"] = GoalFixtures.Json(goal) },
                GoalFixtures.Json(age));
        }

        Age("191 days = 6 months", D(5, 4), "6 months", "Since Mon 5/4/2026 · 191 days (27 weeks)");
        Age("5 days", D(11, 6), "5 days", "Since Fri 11/6/2026 · 5 days");
        Age("1 day", D(11, 10), "1 day", "Since Tue 11/10/2026 · 1 day");
        Age("created today", Today, "0 days", "Since Wed 11/11/2026 · 0 days");
        Age("13 days is still days", D(10, 29), "13 days", "Since Thu 10/29/2026 · 13 days (1 week)");
        Age("20 days = 2 weeks", D(10, 22), "2 weeks", "Since Thu 10/22/2026 · 20 days (2 weeks)");
        Age("under 2 months stays in weeks", D(9, 20), "7 weeks", "Since Sun 9/20/2026 · 52 days (7 weeks)");
        Age("1 year", D(11, 11, 2025), "1 year", "Since Tue 11/11/2025 · 365 days (52 weeks)");
        Age("1 year 2 months", D(9, 1, 2025), "1 year 2 months", "Since Mon 9/1/2025 · 436 days (62 weeks)");
    }

    // ---------- J. Weekly review suggestions (5.8) ----------
    private static void WeeklyReviewSuggestions()
    {
        Goal weekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(9, 1), id: 590);
        List<GoalEntry> Weeks(Goal goal, double a, double b, double c) =>
        [
            E(goal, D(10, 13), 50), E(goal, D(10, 20), a), E(goal, D(10, 27), b), E(goal, D(11, 3), c), E(goal, D(11, 9), 30),
        ];

        List<GoalEntry> behind = Weeks(weekly, 320, 100, 200);
        GoalReviewSuggestion adjust = GoalReviewSuggestion.For(weekly, Data([], behind), Today, GoalWeekStart.Sunday);
        Check("review/behind in 2 of the last 3 weeks → Adjust the target", adjust is { Choice: GoalReviewChoice.Adjust, BehindPeriods: 2, PeriodsChecked: 3 }, adjust.ToString());
        Snap("review", "behind 2 of 3 → adjust", weekly, [], behind, from: D(9, 1));

        List<GoalEntry> fine = Weeks(weekly, 100, 320, 300);
        GoalReviewSuggestion keep = GoalReviewSuggestion.For(weekly, Data([], fine), Today, GoalWeekStart.Sunday);
        Check("review/behind in 1 of 3 → Keep going", keep is { Choice: GoalReviewChoice.KeepGoing, BehindPeriods: 1 }, keep.ToString());
        Snap("review", "behind 1 of 3 → keep going", weekly, [], fine, from: D(9, 1));

        List<GoalEntry> quiet = [E(weekly, D(10, 10), 300), E(weekly, D(10, 15), 300)];
        GoalReviewSuggestion pause = GoalReviewSuggestion.For(weekly, Data([], quiet), Today, GoalWeekStart.Sunday);
        Check("review/no activity for 3 weeks → Pause", pause is { Choice: GoalReviewChoice.Pause, Quiet: true }, pause.ToString());
        Snap("review", "quiet 3 weeks → pause", weekly, [], quiet, from: D(9, 1));

        Goal book = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 30, GoalUnit.Minutes, GoalDirection.AtLeast, 9000, D(1, 31, 2027)), [Rule(GoalSourceType.Hand)], D(10, 1), id: 591);
        List<GoalEntry> bookEntries = [.. Range(D(10, 1), D(11, 10)).Select(day => E(book, day, 40)), E(book, Today, 40)];
        GoalReviewSuggestion late = GoalReviewSuggestion.For(book, Data([], bookEntries), Today, GoalWeekStart.Sunday);
        Check("review/every day met but the projected finish is far past the date → Adjust", late is { Choice: GoalReviewChoice.Adjust, BehindPeriods: 0 } && late.ProjectedFinish > D(1, 31, 2027), late.ToString());
        Snap("review", "projected finish late → adjust", book, [], bookEntries, from: D(10, 1));

        List<GoalEntry> change = [E(weekly, D(9, 20), 100), E(weekly, D(10, 20), 150)];
        GoalReviewSuggestion facts = GoalReviewSuggestion.For(weekly, Data([], change), Today, GoalWeekStart.Sunday);
        Check("review/30-day change is a fact pill (+50%)", facts.ChangePercent30 is double pct && Math.Abs(pct - 50) < 1e-9, facts.ToString());
    }

    // ---------- K. Heatmap steps ----------
    private static void HeatmapSteps()
    {
        Goal goal = G(GoalKind.Time, Daily(20), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 600);
        IReadOnlyList<SyncSession> sessions =
        [
            S(D(11, 6), 9, 0, 9, 10, Spanish()), S(D(11, 7), 9, 0, 9, 20, Spanish()), S(D(11, 8), 9, 0, 9, 29, Spanish()), S(D(11, 9), 9, 0, 9, 30, Spanish()),
        ];
        GoalSourceData data = Data([sessions]);
        int Heat(DateOnly day) => GoalHeat.Step(goal, DayOf(goal, data, day));
        Check("heat/0, under, at, at (29 < 150%), well over (30 = 150%)", Heat(D(11, 5)) == 0 && Heat(D(11, 6)) == 1 && Heat(D(11, 7)) == 2 && Heat(D(11, 8)) == 2 && Heat(D(11, 9)) == 3,
            $"{Heat(D(11, 5))} {Heat(D(11, 6))} {Heat(D(11, 7))} {Heat(D(11, 8))} {Heat(D(11, 9))}");
        Goal paused = goal with { Id = Id(601), Pauses = [new GoalPauseStretch(D(11, 9), D(11, 10))] };
        Eq("heat/a paused day is 0 (drawn hatched)", GoalHeat.Step(paused, DayOf(paused, data, D(11, 9))), 0);
        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 20)], D(10, 1), id: 602);
        Check("heat/habit: ticked itself at 20 = at, 30 = well over", GoalHeat.Step(habit, DayOf(habit, data, D(11, 7))) == 2 && GoalHeat.Step(habit, DayOf(habit, data, D(11, 9))) == 3);
        Snap("heat", "0 / under / at / well over", goal, [sessions], null);
    }

    // ---------- L. Status per kind (5.5) ----------
    private static void StatusPerKind()
    {
        Goal weekly = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(10, 1), id: 610);
        GoalPeriodStatus Weekly(DateOnly today, params DateOnly[] ticks) => GoalStatus.ThisPeriod(weekly, Data([], ticks.Select(day => E(weekly, day, 1)).ToList()), today, GoalWeekStart.Sunday);
        Eq("status/3 of 7: nothing yet with slack (4 days left) → Not due yet", Weekly(Today), GoalPeriodStatus.NotDueYet);
        Eq("status/3 of 7: one done, 4 days left → On track", Weekly(Today, D(11, 8)), GoalPeriodStatus.OnTrack);
        Eq("status/3 of 7: nothing done, 3 days left → On track (due now)", Weekly(D(11, 12)), GoalPeriodStatus.OnTrack);
        Eq("status/3 of 7: nothing done, 2 days left → Behind", Weekly(D(11, 13)), GoalPeriodStatus.Behind);
        Eq("status/3 of 7: three done → On track", Weekly(D(11, 13), D(11, 8), D(11, 9), D(11, 10)), GoalPeriodStatus.OnTrack);
        Snap("status", "3 of 7 nothing yet", weekly, [], [], from: D(11, 1));

        Goal amount = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(10, 1), id: 611);
        GoalPeriodStatus Amount(DateOnly today, double done) => GoalStatus.ThisPeriod(amount, Data([], done > 0 ? [E(amount, D(11, 8), done)] : []), today, GoalWeekStart.Sunday);
        Eq("status/weekly amount: 150 by Wed (pace line 128.6) → On track", Amount(Today, 150), GoalPeriodStatus.OnTrack);
        Eq("status/weekly amount: 100 by Wed → Behind", Amount(Today, 100), GoalPeriodStatus.Behind);
        Eq("status/weekly amount: met → On track", Amount(D(11, 9), 300), GoalPeriodStatus.OnTrack);
        Eq("status/weekly amount: the week's first day with nothing → Not due yet", Amount(D(11, 8), 0), GoalPeriodStatus.NotDueYet);
        Snap("status", "weekly amount behind", amount, [], [E(amount, D(11, 8), 100)], from: D(11, 1));

        Goal capped = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 120, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.ScreenTime)], D(10, 1), id: 612);
        List<GoalEntry> over = [E(capped, D(11, 8), 90, GoalEntrySource.ScreenTime), E(capped, D(11, 9), 40, GoalEntrySource.ScreenTime)];
        Eq("status/weekly at most: over the cap → Behind", GoalStatus.ThisPeriod(capped, Data([], over), Today, GoalWeekStart.Sunday), GoalPeriodStatus.Behind);
        Snap("status", "weekly at most over the cap", capped, [], over, from: D(11, 1));

        Goal trackOnly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, null, GoalUnit.Minutes), [Rule(GoalSourceType.FocusAll)], D(10, 1), builtIn: true, id: 613);
        IReadOnlyList<SyncSession> some = [S(D(11, 9), 9, 0, 10, 0)];
        Eq("status/Deep work tracking only: nothing asked → Not due yet", GoalStatus.ThisPeriod(trackOnly, Data([some]), Today, GoalWeekStart.Sunday), GoalPeriodStatus.NotDueYet);
        Check("status/tracking only: a past day with focus reads counted, an empty one not due (never missed)",
            DayOf(trackOnly, Data([some]), D(11, 9)).Status == GoalDayStatus.CountedTickedItself && DayOf(trackOnly, Data([some]), D(11, 10)).Status == GoalDayStatus.NotDue);
        Snap("status", "deep work tracking only", trackOnly, [some], null);

        Goal deepWeekly = G(GoalKind.Time, Daily(60), [Rule(GoalSourceType.FocusAll)], D(10, 1), builtIn: true, id: 614) with { SecondTarget = new GoalTarget(GoalPeriod.Week, 600, GoalUnit.Minutes) };
        IReadOnlyList<SyncSession> week = [S(D(11, 8), 9, 0, 12, 0), S(D(11, 9), 9, 0, 11, 0)];
        Eq("status/Deep work's weekly target read through SecondTarget (300 by Wed vs line 257) → On track",
            GoalStatus.ThisPeriod(deepWeekly with { Target = deepWeekly.SecondTarget! }, Data([week]), Today, GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
    }

    // ---------- O. Review fixes (Opus review of ae6292ae) ----------
    private static void ReviewFixes()
    {
        Goal spanish = G(GoalKind.Time, Daily(15), [Rule(GoalSourceType.FocusLabel, label: "Spanish")], D(10, 1), id: 650, name: "Spanish");
        var card = new SyncDeviceCard(Id(4242), "PC", "Pc", "1", DateTimeOffset.MinValue, [], false, new Dictionary<Guid, DateTimeOffset>());
        DateOnly day = D(11, 10);

        // P1: one PC session 9:00-11:30 with a 90-min break, Spanish checklist. The PC counts 60; a receiver sees two pieces 90 min
        // apart, only the first with the checklist, and counts 30 (the documented undercount, Q360).
        var longBreak = new SessionRecord(At(day, 9), SessionMode.Manual, null, At(day, 11, 30), SessionEventKind.Ended, null,
            Away: [new AwayStretch(At(day, 9, 30), At(day, 11), AwayKind.Break)]);
        SyncFile p1 = SyncFileBuilder.Build(card, [longBreak], [], _ => false, _ => "Work", false, null, [], Now, Zone, null, _ => Spanish());
        GoalSourceData p1Pc = new(GoalFocusAttribution.FromRecords([longBreak], _ => Spanish(), _ => false, false, Now, Zone), [], Zone);
        Check("edge/P1 long step-away: the PC counts the whole session (60), a receiver only the first piece (30)",
            GoalCounting.Day(spanish, p1Pc, day, Today).Minutes == 60 && DayOf(spanish, Data([p1.Sessions]), day).Minutes == 30 && p1.Sessions.Count == 2);
        Snap("attribution", "edge P1: a step-away over an hour undercounts on a receiver (30 of 60)", spanish, [p1.Sessions], null);

        // P2: two sessions 30 min apart, same profile, the first labelled, the second with no checklist. The PC counts 30; a receiver
        // reads the second as the first's continuation and counts 90 (the documented over-join, Q360).
        var first = new SessionRecord(At(day, 9), SessionMode.Manual, null, At(day, 9, 30), SessionEventKind.Ended, null);
        var second = new SessionRecord(At(day, 10), SessionMode.Manual, null, At(day, 11), SessionEventKind.Ended, null);
        IReadOnlyList<SessionRecord> both = [second, first];
        Func<DateTimeOffset, IReadOnlyList<SessionTask>?> tasksOf = start => start == first.StartedAt ? Spanish() : null;
        SyncFile p2 = SyncFileBuilder.Build(card, both, [], _ => false, _ => "Work", false, null, [], Now, Zone, null, tasksOf);
        GoalSourceData p2Pc = new(GoalFocusAttribution.FromRecords(both, tasksOf, _ => false, false, Now, Zone), [], Zone);
        Check("edge/P2 a checklist-less session within an hour: the PC counts 30, a receiver joins it (90)",
            GoalCounting.Day(spanish, p2Pc, day, Today).Minutes == 30 && DayOf(spanish, Data([p2.Sessions]), day).Minutes == 90);
        Snap("attribution", "edge P2: a second session within the hour is joined on a receiver (90 of 30)", spanish, [p2.Sessions], null);

        // Deep work counts all focus and nothing else, whatever its stored record says (plan §3b 6), by its flag or its fixed id.
        Guid category = Id(651);
        Goal deepStored = G(GoalKind.Time, Daily(120),
            [Rule(GoalSourceType.FocusLabel, label: "Spanish"), Rule(GoalSourceType.Hand), Rule(GoalSourceType.CalendarCategory, calendar: category)], D(10, 1), id: 652) with
        {
            Id = Goal.DeepWorkId,
            BuiltIn = false,
        };
        IReadOnlyList<SyncSession> pc = [S(Today, 9, 0, 9, 30, Spanish()), S(Today, 10, 0, 10, 45, [Task("Mail", "Work")])];
        List<GoalEntry> deepHand = [E(deepStored, Today, 45), E(deepStored, Today, 30, time: new TimeOnly(14, 0))];
        var deepCalendar = new Dictionary<Guid, IReadOnlyList<LocalWindow>> { [category] = [new LocalWindow(Today.ToDateTime(new TimeOnly(15, 0)), Today.ToDateTime(new TimeOnly(16, 0)))] };
        GoalDayState deepDay = DayOf(deepStored, Data([pc], deepHand, true, deepCalendar), Today);
        Check("deep work/counts all focus (75) and ignores hand entries, calendar and a label rule in its record", deepDay.Minutes == 75 && !deepDay.ByHand
            && deepDay.Sources.SequenceEqual([GoalSourceType.FocusAll]), $"{deepDay.Minutes} {string.Join(",", deepDay.Sources)}");
        Snap("deep-work", "all focus only, whatever the record says", deepStored, [pc], deepHand);
        Check("deep work/the editor may add only all focus to Deep work",
            GoalSources.AllowedFor(deepStored, GoalSourceType.FocusAll) && !GoalSources.AllowedFor(deepStored, GoalSourceType.Hand)
            && !GoalSources.AllowedFor(deepStored, GoalSourceType.CalendarCategory) && !GoalSources.AllowedFor(deepStored, GoalSourceType.HealthSteps));
        Check("deep work/other goals take any available source but all focus and the Coming soon ones (GS5a: the task goal link is available now)",
            !GoalSources.AllowedFor(spanish, GoalSourceType.FocusAll) && GoalSources.AllowedFor(spanish, GoalSourceType.Hand)
            && GoalSources.AllowedFor(spanish, GoalSourceType.FocusTag) && GoalSources.AllowedFor(spanish, GoalSourceType.GoalField)
            && !GoalSources.AllowedFor(spanish, GoalSourceType.HealthWeight));
        Check("deep work/its one rule has the stored record's id", GoalSources.DeepWorkRule.Id == Guid.Parse("d33b0a11-6f0c-4e2a-9d51-0000000000f1"));

        // Review: a passed date with the target unmet → Adjust; an at-most goal with nothing used isn't quiet; a new goal has no pace yet.
        Goal book = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 100, GoalUnit.Minutes, GoalDirection.AtLeast, 9000, D(11, 1)), [Rule(GoalSourceType.Hand)], D(9, 1), id: 653);
        List<GoalEntry> bookEntries = Range(D(9, 1), D(11, 10)).Select(d => E(book, d, 20)).ToList();
        GoalReviewSuggestion passedReview = GoalReviewSuggestion.For(book, Data([], bookEntries), Today, GoalWeekStart.Sunday);
        Check("review/the date has passed with the target unmet → Adjust (every week met)", passedReview is { Choice: GoalReviewChoice.Adjust, BehindPeriods: 0 }, passedReview.ToString());
        Snap("review", "date passed, unmet → adjust", book, [], bookEntries, from: D(10, 29));

        Goal cap = G(GoalKind.Time, Daily(30, direction: GoalDirection.AtMost), [Rule(GoalSourceType.ScreenTime)], D(9, 1), id: 654);
        List<GoalEntry> capEntries = Range(D(9, 1), D(11, 10)).Select(d => E(cap, d, d < D(10, 15) ? 20 : 0, GoalEntrySource.ScreenTime)).ToList();
        Eq("review/an at-most goal with no use for weeks is kept, not paused", GoalReviewSuggestion.For(cap, Data([], capEntries), Today, GoalWeekStart.Sunday).Choice, GoalReviewChoice.KeepGoing);
        Snap("review", "at most with no use → keep going", cap, [], capEntries, from: D(10, 29));

        Goal fresh = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 30, GoalUnit.Minutes, GoalDirection.AtLeast, 600, D(12, 31)), [Rule(GoalSourceType.Hand)], D(11, 10), id: 655);
        Eq("review/a goal made yesterday has no pace yet → Keep going", GoalReviewSuggestion.For(fresh, Data([], []), Today, GoalWeekStart.Sunday).Choice, GoalReviewChoice.KeepGoing);
        Snap("review", "new goal without pace history → keep going", fresh, [], [], from: D(11, 10));

        // A weekly level with no long-term target (P10): met once the week's latest value reaches it.
        Goal reach = G(GoalKind.Amount, new GoalTarget(GoalPeriod.Week, 175, GoalUnit.Lb, GoalDirection.Reach), [Rule(GoalSourceType.Hand)], D(10, 1), id: 656);
        List<GoalEntry> reachEntries = [E(reach, D(10, 1), 180), E(reach, D(11, 9), 174)];
        Eq("status/a weekly level reached this week → On track", GoalStatus.ThisPeriod(reach, Data([], reachEntries), Today, GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
        Eq("status/a weekly level not reached, no date → Not due yet",
            GoalStatus.ThisPeriod(reach, Data([], [E(reach, D(10, 1), 180), E(reach, D(11, 9), 177)]), Today, GoalWeekStart.Sunday), GoalPeriodStatus.NotDueYet);
        Snap("status", "weekly level, amount only", reach, [], reachEntries, from: D(11, 1));

        // Reminders: weekdays by name.
        var reminder = new GoalReminder(Id(657), spanish.Id, GoalReminderDays.Weekdays, new TimeOnly(8, 0), 0, Now, Weekdays: [GoalWeekday.Monday, GoalWeekday.Sunday], Reason: "Before work");
        string reminderJson = JsonSerializer.Serialize(reminder, SyncJson.Options);
        Check("json/a reminder's weekdays are written by name", reminderJson.Contains("\"weekdays\":[\"Monday\",\"Sunday\"]") && reminderJson.Contains("\"days\":\"Weekdays\""), reminderJson);
        GoalReminder? reminderBack = JsonSerializer.Deserialize<GoalReminder>(reminderJson, SyncJson.Options);
        Check("json/a reminder round-trips (and the weekday converts to DayOfWeek)",
            reminderBack is not null && JsonSerializer.Serialize(reminderBack, SyncJson.Options) == reminderJson && (DayOfWeek)reminderBack.Weekdays![0] == DayOfWeek.Monday);
        Check("json/an older reminder with numbered weekdays still reads", JsonSerializer.Deserialize<GoalReminder>(reminderJson.Replace("[\"Monday\",\"Sunday\"]", "[1,0]"), SyncJson.Options)?.Weekdays?.SequenceEqual([GoalWeekday.Monday, GoalWeekday.Sunday]) == true);
        GoalFixtures.Add("reminder", "AccountabiliBuddy.Core.Goals.GoalReminder (JSON shape)", "weekdays by name",
            new JsonObject { ["json"] = reminderJson }, new JsonObject { ["weekdays"] = new JsonArray("Monday", "Sunday"), ["json"] = reminderJson });

        // DST (America/Chicago): goals count local wall-clock windows exactly as DeepWork (the Deep work card) does, so they agree on
        // the night the clocks change (both read 2 h for a 3-hour fall-back session and 2 h for a 1-hour spring-forward one; Q384).
        TimeZoneInfo chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        Goal deep = G(GoalKind.Time, Daily(120), [Rule(GoalSourceType.FocusAll)], D(3, 1), builtIn: true, id: 658);
        var dstCases = new (string Name, DateOnly Day, DateTimeOffset Start, DateTimeOffset End)[]
        {
            ("fall back 11/1: 0:30 CDT to 2:30 CST", D(11, 1), new DateTimeOffset(2026, 11, 1, 0, 30, 0, TimeSpan.FromHours(-5)), new DateTimeOffset(2026, 11, 1, 2, 30, 0, TimeSpan.FromHours(-6))),
            ("spring forward 3/8: 1:30 CST to 3:30 CDT", D(3, 8), new DateTimeOffset(2026, 3, 8, 1, 30, 0, TimeSpan.FromHours(-6)), new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-5))),
        };
        foreach ((string name, DateOnly dstDay, DateTimeOffset start, DateTimeOffset end) in dstCases)
        {
            var dstRecord = new SessionRecord(start, SessionMode.Manual, null, end, SessionEventKind.Ended, null);
            double deepWork = DeepWork.Days([dstRecord], [], _ => false, false, dstDay, dstDay, Now, chicago)[0].Focused.TotalMinutes;
            double local = GoalCounting.Day(deep, new GoalSourceData(GoalFocusAttribution.FromRecords([dstRecord], _ => null, _ => false, false, Now, chicago), [], chicago), dstDay, Today).Minutes;
            IReadOnlyList<SyncSession> device = [new SyncSession(start, end, "Work", false)];
            double synced = GoalCounting.Day(deep, new GoalSourceData(GoalFocusAttribution.FromSynced(device, Now, chicago), [], chicago), dstDay, Today).Minutes;
            Check($"dst/{name}: goals = DeepWork ({deepWork}) from records and from the synced shape", local == deepWork && synced == deepWork, $"{local} {synced} {deepWork}");
            GoalFixtures.Add("dst", "AccountabiliBuddy.Core.Goals.GoalCounting.Day (zone America/Chicago)", name,
                new JsonObject
                {
                    ["zoneId"] = "America/Chicago", ["now"] = GoalFixtures.Json(Now), ["today"] = GoalFixtures.Json(Today), ["day"] = GoalFixtures.Json(dstDay),
                    ["goal"] = GoalFixtures.Json(deep), ["devices"] = new JsonArray(GoalFixtures.Json(device)),
                },
                new JsonObject { ["minutes"] = synced });
        }

        // Month boundaries.
        Goal habit = G(GoalKind.Habit, HabitDaily(), [Rule(GoalSourceType.Hand)], D(10, 1), id: 659);
        List<GoalEntry> ticks = Range(D(10, 26), D(11, 2)).Select(d => E(habit, d, 1)).ToList();
        GoalSourceData tickData = Data([], ticks);
        Eq("month/a daily streak runs across Oct → Nov (8, today hit)", GoalStreak.Count(habit, tickData, D(11, 2), GoalWeekStart.Sunday), 8);
        Eq("month/the strip agrees across the month (7 before today)", SolidBeforeToday(GoalStrip14.For(habit, tickData, D(11, 2))), 7);
        Snap("month", "daily streak across Oct → Nov", habit, [], ticks, today: D(11, 2));

        Goal monthly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Month, 600, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(9, 1), id: 660);
        List<GoalEntry> months = [E(monthly, D(9, 15), 600), E(monthly, D(10, 15), 700), E(monthly, D(11, 20), 650)];
        GoalSourceData monthData = Data([], months);
        Eq("month/Dec 1, nothing yet → Not due yet", GoalStatus.ThisPeriod(monthly, monthData, D(12, 1), GoalWeekStart.Sunday), GoalPeriodStatus.NotDueYet);
        Eq("month/Nov 30 with 650 of 600 → On track", GoalStatus.ThisPeriod(monthly, monthData, D(11, 30), GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
        Eq("month/streak on Dec 1: Sep, Oct, Nov met = 3", GoalStreak.Count(monthly, monthData, D(12, 1), GoalWeekStart.Sunday), 3);
        Snap("month", "monthly target on Dec 1", monthly, [], months, today: D(12, 1), from: D(11, 18));

        Goal weekly = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(10, 1), id: 661);
        List<GoalEntry> weekTicks = [E(weekly, D(11, 29), 1), E(weekly, D(11, 30), 1)];
        Eq("month/a week across Nov → Dec counts both months' days (2 of 3, 4 days left) → On track",
            GoalStatus.ThisPeriod(weekly, Data([], weekTicks), D(12, 2), GoalWeekStart.Sunday), GoalPeriodStatus.OnTrack);
        Snap("month", "3 of 7 across Nov → Dec", weekly, [], weekTicks, today: D(12, 2), from: D(11, 22));
    }

    // ---------- M. Sources, N. JSON shape ----------
    private static void SourcesAndJsonShape()
    {
        Eq("sources/#tag rules are PC only (plan §3b 5)", GoalSources.AvailabilityOf(GoalSourceType.FocusTag), GoalSourceAvailability.PcOnly);
        Eq("sources/the task goal field counts on every device (GS5b: the phone links tasks)", GoalSources.AvailabilityOf(GoalSourceType.GoalField), GoalSourceAvailability.Everywhere);
        Eq("sources/milestone tasks count on every device (GS5b: the phone links tasks)", GoalSources.AvailabilityOf(GoalSourceType.MilestoneTasks), GoalSourceAvailability.Everywhere);
        Eq("sources/weight is Coming soon (ADR 81)", GoalSources.AvailabilityOf(GoalSourceType.HealthWeight), GoalSourceAvailability.ComingSoon);
        Eq("sources/calendar is PC only (plan §3b 7)", GoalSources.AvailabilityOf(GoalSourceType.CalendarCategory), GoalSourceAvailability.PcOnly);
        Eq("sources/label focus counts everywhere", GoalSources.AvailabilityOf(GoalSourceType.FocusLabel), GoalSourceAvailability.Everywhere);

        Goal goal = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 15)], D(10, 1), id: 620, name: "Spanish");
        string json = JsonSerializer.Serialize(goal, SyncJson.Options);
        Check("json/camelCase names, enums by name, nulls left out",
            json.Contains("\"kind\":\"Habit\"") && json.Contains("\"period\":\"Week\"") && json.Contains("\"weeklyDays\":3") && json.Contains("\"type\":\"FocusLabel\"")
            && json.Contains("\"createdAt\"") && !json.Contains("\"notes\"") && !json.Contains("\"deletedAt\""), json);
        Goal? back = JsonSerializer.Deserialize<Goal>(json, SyncJson.Options);
        Check("json/round trip keeps the goal", back is not null && JsonSerializer.Serialize(back, SyncJson.Options) == json);
        var entry = new GoalEntry(Id(9), goal.Id, Today, new TimeOnly(7, 12), 182.4, GoalEntrySource.HealthConnect, At(Today, 7, 13));
        string entryJson = JsonSerializer.Serialize(entry, SyncJson.Options);
        Check("json/an entry: day yyyy-MM-dd, time HH:mm:ss, source by name", entryJson.Contains("\"day\":\"2026-11-11\"") && entryJson.Contains("\"time\":\"07:12:00\"") && entryJson.Contains("\"source\":\"HealthConnect\""), entryJson);
    }

    // ---------- Round 2 R5a: the goal heatmap's grid (month spans and labels with each week start) and its fit (crop, step down) ----------
    private static void HeatmapGridAndFit()
    {
        var end = new DateOnly(2026, 11, 12); // a Thursday
        foreach ((GoalWeekStart start, int thursdayRow) in new[] { (GoalWeekStart.Sunday, 4), (GoalWeekStart.Monday, 3), (GoalWeekStart.Saturday, 5) })
        {
            GoalHeatmapGrid grid = GoalHeatmapGrid.For(GoalHeatmapRange.SixMonths, end, start);
            Check($"heatmap/{start}: the first column starts on the week start, the range on May 13 (six months back, the day after)",
                grid.First.DayOfWeek == GoalPeriods.FirstDay(start) && grid.RangeStart == new DateOnly(2026, 5, 13) && grid.First <= grid.RangeStart && grid.First > grid.RangeStart.AddDays(-7));
            Check($"heatmap/{start}: today sits in the last column, on its weekday's row ({thursdayRow})",
                grid.ColumnOf(end) == grid.Columns - 1 && grid.RowOf(end) == thursdayRow);
            bool roundTrip = true;
            var places = new HashSet<(int, int)>();
            for (DateOnly day = grid.RangeStart; day <= grid.End; day = day.AddDays(1))
            {
                roundTrip &= grid.DayAt(grid.RowOf(day), grid.ColumnOf(day)) == day && grid.Shows(day) && places.Add((grid.RowOf(day), grid.ColumnOf(day)));
            }

            Check($"heatmap/{start}: every shown day has its own cell, and the cell gives the day back", roundTrip && !grid.Shows(grid.RangeStart.AddDays(-1)) && !grid.Shows(end.AddDays(1)));
            Check($"heatmap/{start}: the months shown are May to Nov, labelled 'May'…'Nov', their columns contiguous",
                string.Join(",", grid.Months.Select(month => month.Label)) == "May,Jun,Jul,Aug,Sep,Oct,Nov"
                && grid.Months.Zip(grid.Months.Skip(1)).All(pair => pair.Second.FirstColumn == pair.First.LastColumn || pair.Second.FirstColumn == pair.First.LastColumn + 1));
            Check($"heatmap/{start}: each label is centred over its month's columns",
                grid.Months.All(month => Math.Abs(month.CentreColumn - ((month.FirstColumn + month.LastColumn + 1) / 2.0)) < 1e-9));
            GoalHeatmapMonth june = grid.Months[1];
            var juneFirst = new DateOnly(2026, 6, 1);
            Check($"heatmap/{start}: the first month has no divider; June's starts at June 1's cell (one staircase per month)",
                !grid.Months[0].HasDivider && grid.Months.Skip(1).All(month => month.HasDivider)
                && june.FirstColumn == grid.ColumnOf(juneFirst) && june.FirstRow == grid.RowOf(juneFirst));
        }

        GoalHeatmapGrid sunday = GoalHeatmapGrid.For(GoalHeatmapRange.SixMonths, end, GoalWeekStart.Sunday);
        Eq("heatmap: six months ending Thu 11/12 (weeks from Sun) are 27 columns", sunday.Columns, 27);
        Eq("heatmap: November's label spans the last two columns (Nov 1 is a Sunday)", (sunday.Months[^1].FirstColumn, sunday.Months[^1].LastColumn, sunday.Months[^1].FirstRow), (25, 26, 0));
        GoalHeatmapGrid cropped = sunday.CropOldest(3);
        Check("heatmap: cropping drops the oldest weeks only: the newest stays, the range starts at the new first column, May's label is clipped to what's left",
            cropped.Columns == 24 && cropped.End == end && cropped.RangeStart == sunday.First.AddDays(21) && cropped.ColumnOf(end) == 23
            && cropped.Months[0].Label == "May" && cropped.Months[0].FirstColumn == 0 && !cropped.Months[0].HasDivider);
        Check("heatmap: cropping never removes the newest week", sunday.CropOldest(500).Columns == 1 && sunday.CropOldest(500).Shows(end));

        GoalHeatmapFitResult yearWide = GoalHeatmapFit.Fit(GoalHeatmapRange.Year, end, GoalWeekStart.Sunday, 60);
        GoalHeatmapFitResult yearNarrow = GoalHeatmapFit.Fit(GoalHeatmapRange.Year, end, GoalWeekStart.Sunday, 31);
        GoalHeatmapFitResult sixSlightly = GoalHeatmapFit.Fit(GoalHeatmapRange.SixMonths, end, GoalWeekStart.Sunday, 24);
        GoalHeatmapFitResult sixTooNarrow = GoalHeatmapFit.Fit(GoalHeatmapRange.SixMonths, end, GoalWeekStart.Sunday, 20);
        GoalHeatmapFitResult monthTiny = GoalHeatmapFit.Fit(GoalHeatmapRange.OneMonth, end, GoalWeekStart.Sunday, 2);
        Check("heatmap/fit: a year that fits shows whole, nothing cropped", yearWide.Range == GoalHeatmapRange.Year && yearWide.CroppedColumns == 0 && !yearWide.SteppedDown);
        Check("heatmap/fit: a year that would lose more than a month steps down to 6 months (the title stays true)",
            yearNarrow.Range == GoalHeatmapRange.SixMonths && yearNarrow.SteppedDown && yearNarrow.CroppedColumns == 0);
        Check("heatmap/fit: up to a month cropped keeps the range (6 months, 3 weeks cropped from the left)",
            sixSlightly.Range == GoalHeatmapRange.SixMonths && sixSlightly.CroppedColumns == 3 && sixSlightly.Grid.Columns == 24 && !sixSlightly.SteppedDown);
        Check("heatmap/fit: more than a month cropped steps 6 months down to 3", sixTooNarrow.Range == GoalHeatmapRange.ThreeMonths && sixTooNarrow.Grid.Columns <= 20);
        Check("heatmap/fit: a month never steps lower: it crops to what fits (never fewer than one week)",
            monthTiny.Range == GoalHeatmapRange.OneMonth && monthTiny.Grid.Columns == 2 && GoalHeatmapFit.Fit(GoalHeatmapRange.OneMonth, end, GoalWeekStart.Sunday, 0).Grid.Columns == 1);
        Check("heatmap/fit: 'about a month' is 4 weeks: 4 cropped keeps the range, 5 steps down",
            GoalHeatmapFit.Fit(GoalHeatmapRange.SixMonths, end, GoalWeekStart.Sunday, 23).Range == GoalHeatmapRange.SixMonths
            && GoalHeatmapFit.Fit(GoalHeatmapRange.SixMonths, end, GoalWeekStart.Sunday, 22).Range == GoalHeatmapRange.ThreeMonths);

        Eq("heatmap/step: ‹ from the latest 6 months ends the day before its first day (May 12)", GoalHeatmapGrid.Step(GoalHeatmapRange.SixMonths, end, -1, end), new DateOnly(2026, 5, 12));
        Eq("heatmap/step: › from there comes back to today", GoalHeatmapGrid.Step(GoalHeatmapRange.SixMonths, new DateOnly(2026, 5, 12), 1, end), end);
        Eq("heatmap/step: › never goes past today", GoalHeatmapGrid.Step(GoalHeatmapRange.Year, new DateOnly(2026, 6, 1), 1, end), end);
        Eq("heatmap/step: a year back from today", GoalHeatmapGrid.Step(GoalHeatmapRange.Year, end, -1, end), new DateOnly(2025, 11, 12));
        Check("heatmap/range: the year starts on Nov 13 2025 and spans 53 columns from a Sunday start; months Nov to Nov",
            GoalHeatmapGrid.For(GoalHeatmapRange.Year, end, GoalWeekStart.Sunday) is { RangeStart.Year: 2025, Columns: 53 } yearGrid
            && yearGrid.RangeStart == new DateOnly(2025, 11, 13) && yearGrid.Months.Count == 13 && yearGrid.Months[0].Label == "Nov" && yearGrid.Months[^1].Label == "Nov");
    }

    // ---------- Round 2 R5b2: goal reminder times, the morning-after nudge, the review's Adjust numbers (Core) ----------
    private static void ReminderTimesNudgeAndAdjust()
    {
        // Today is Wed 11/11/2026 in a fixed -5:00 zone.
        GoalReminder R(GoalReminderDays days, int hour, DateTimeOffset edited, IReadOnlyList<GoalWeekday>? weekdays = null, DateOnly? date = null, bool repeat = true) =>
            new(NextId(), Id(500), days, new TimeOnly(hour, 0), 1, edited, weekdays, date, repeat);
        DateTimeOffset setMonday = At(D(11, 9), 12);
        GoalReminder every = R(GoalReminderDays.EveryDay, 20, setMonday);
        Eq("r5b2/times: every day at 8:00 PM rings on a later day at its local time", GoalReminderTimes.On(every, Today, Zone), At(Today, 20));
        Eq("r5b2/times: never for a moment before it was set (8:00 AM on the day it was set at noon)", GoalReminderTimes.On(R(GoalReminderDays.EveryDay, 8, setMonday), D(11, 9), Zone), null);
        Eq("r5b2/times: ...but the next day it rings", GoalReminderTimes.On(R(GoalReminderDays.EveryDay, 8, setMonday), D(11, 10), Zone), At(D(11, 10), 8));
        GoalReminder fridays = R(GoalReminderDays.Weekdays, 9, setMonday, [GoalWeekday.Friday]);
        Check("r5b2/times: a weekday reminder rings on its weekday only", GoalReminderTimes.On(fridays, D(11, 13), Zone) == At(D(11, 13), 9) && GoalReminderTimes.On(fridays, Today, Zone) is null);
        GoalReminder onceFriday = R(GoalReminderDays.Weekdays, 9, setMonday, [GoalWeekday.Friday], repeat: false);
        Check("r5b2/times: a weekday reminder that doesn't repeat rings on its first weekday after it was set, not the week after",
            GoalReminderTimes.On(onceFriday, D(11, 13), Zone) == At(D(11, 13), 9) && GoalReminderTimes.On(onceFriday, D(11, 20), Zone) is null);
        GoalReminder onDate = R(GoalReminderDays.Date, 18, setMonday, date: D(12, 5));
        Check("r5b2/times: 'On a date' and 'Today' ring on their date only", GoalReminderTimes.On(onDate, D(12, 5), Zone) == At(D(12, 5), 18) && GoalReminderTimes.On(onDate, D(12, 6), Zone) is null);
        Check("r5b2/times: a deleted reminder never rings", GoalReminderTimes.On(every with { DeletedAt = setMonday }, Today, Zone) is null);
        Eq("r5b2/times: the nudge rings at 9:00 AM local", GoalReminderTimes.NudgeOn(Today, Zone), At(Today, 9));

        // The nudge: ticked Sun and Mon, Tuesday missed -> it dropped below pace with yesterday (Wed morning), and not again on Thursday.
        Goal floss = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, null, GoalUnit.YesNo), [Rule(GoalSourceType.Hand)], D(10, 1), id: 951, name: "Floss");
        GoalSourceData ticks = Data([], [E(floss, D(11, 8), 1), E(floss, D(11, 9), 1)]);
        Check("r5b2/nudge: dropped below pace with yesterday (Tuesday missed): due this morning", GoalNudge.DroppedBehind(floss, ticks, Today, GoalWeekStart.Sunday));
        Check("r5b2/nudge: still behind the next day, but no new drop: no second nudge", !GoalNudge.DroppedBehind(floss, ticks, Today.AddDays(1), GoalWeekStart.Sunday));
        Check("r5b2/nudge: a goal on track isn't nudged",
            !GoalNudge.DroppedBehind(floss, Data([], [E(floss, D(11, 8), 1), E(floss, D(11, 9), 1), E(floss, D(11, 10), 1)]), Today, GoalWeekStart.Sunday));
        Goal pausedFloss = floss with { Pauses = [new GoalPauseStretch(D(11, 10))] };
        Check("r5b2/nudge: a goal paused yesterday or today isn't nudged", !GoalNudge.DroppedBehind(pausedFloss, ticks, Today, GoalWeekStart.Sunday));

        // The review's Adjust numbers.
        Goal dated = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes, TargetAmount: 3000, TargetDate: D(1, 31, 2027)), [Rule(GoalSourceType.Hand)], D(9, 1), id: 952);
        GoalReviewSuggestion late = new(GoalReviewChoice.Adjust, 0, 3, 0, null, 10, D(3, 3, 2027), false);
        Eq("r5b2/adjust: a long-term target finishing late at this pace: the date moves to that finish",
            GoalReviewAdjustment.For(dated, late, Today), new GoalReviewAdjustment(D(3, 3, 2027), null, null));
        Goal threeDays = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(9, 1), id: 953);
        GoalReviewSuggestion behind = new(GoalReviewChoice.Adjust, 2, 3, 2, null, 0.2, null, false);
        Eq("r5b2/adjust: 'N of the period's days' asks one day fewer", GoalReviewAdjustment.For(threeDays, behind, Today), new GoalReviewAdjustment(null, null, 2));
        Goal weekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(9, 1), id: 954);
        Eq("r5b2/adjust: an amount above the pace drops to the pace's amount for the period (time to 5 minutes)",
            GoalReviewAdjustment.For(weekly, behind with { PacePerDay = 31 }, Today), new GoalReviewAdjustment(null, 215, null));
        Eq("r5b2/adjust: nothing to suggest when the pace already covers the amount", GoalReviewAdjustment.For(weekly, behind with { PacePerDay = 50 }, Today), null);
        Eq("r5b2/adjust: a daily habit has no numbers to pre-fill", GoalReviewAdjustment.For(floss, behind, Today), null);
    }

    // ---------- Round 2 R6b3: parity cases for the phone's goal reminders and review (reminder-times, nudge, adjust) ----------
    private static void PhoneReminderAndReviewParity()
    {
        TimeZoneInfo chicagoZone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        DateTimeOffset setMon = At(D(11, 9), 12);
        void Times(string name, GoalReminder reminder, DateOnly day, bool chicago = false)
        {
            TimeZoneInfo zone = chicago ? chicagoZone : Zone;
            DateTimeOffset? at = GoalReminderTimes.On(reminder, day, zone);
            var input = new JsonObject { ["reminder"] = GoalFixtures.Json(reminder), ["day"] = GoalFixtures.Json(day) };
            if (chicago) input["zoneId"] = "America/Chicago"; else input["zoneOffsetMinutes"] = GoalsWorld.ZoneOffsetMinutes;
            GoalFixtures.Add("reminder-times", "AccountabiliBuddy.Core.Goals.GoalReminderTimes.On / NudgeOn", name, input,
                new JsonObject { ["at"] = GoalFixtures.Json(at), ["nudge"] = GoalFixtures.Json(GoalReminderTimes.NudgeOn(day, zone)) });
        }

        GoalReminder Rem(GoalReminderDays days, int hour, int minute, DateTimeOffset edited, IReadOnlyList<GoalWeekday>? weekdays = null, DateOnly? date = null, bool repeat = true, DateTimeOffset? deleted = null) =>
            new(Id(9100 + hour * 60 + minute), Id(500), days, new TimeOnly(hour, minute), 1, edited, weekdays, date, repeat, DeletedAt: deleted);
        Times("every day at 8:00 PM, a later day", Rem(GoalReminderDays.EveryDay, 20, 0, setMon), Today);
        Times("every day at 8:00 AM, the day it was set at noon: none", Rem(GoalReminderDays.EveryDay, 8, 0, setMon), D(11, 9));
        Times("every day at 8:00 AM, the next day", Rem(GoalReminderDays.EveryDay, 8, 0, setMon), D(11, 10));
        Times("every day at 8:00 PM, set at noon the same day: rings", Rem(GoalReminderDays.EveryDay, 20, 0, setMon), D(11, 9));
        Times("Fridays on a Friday", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Friday]), D(11, 13));
        Times("Fridays on a Wednesday: none", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Friday]), Today);
        Times("once on Friday, the first Friday", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Friday], repeat: false), D(11, 13));
        Times("once on Friday, the week after: none", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Friday], repeat: false), D(11, 20));
        Times("once on Monday at 9:00 AM set Monday noon: next Monday", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Monday], repeat: false), D(11, 16));
        Times("once on Monday at 9:00 AM set Monday noon: not that Monday", Rem(GoalReminderDays.Weekdays, 9, 0, setMon, [GoalWeekday.Monday], repeat: false), D(11, 9));
        Times("several weekdays (Mon, Wed)", Rem(GoalReminderDays.Weekdays, 7, 30, setMon, [GoalWeekday.Monday, GoalWeekday.Wednesday]), Today);
        Times("on a date, that date", Rem(GoalReminderDays.Date, 18, 0, setMon, date: D(12, 5)), D(12, 5));
        Times("on a date, the next day: none", Rem(GoalReminderDays.Date, 18, 0, setMon, date: D(12, 5)), D(12, 6));
        Times("today, its day", Rem(GoalReminderDays.Today, 21, 0, setMon, date: D(11, 9)), D(11, 9));
        Times("today, a later day: none", Rem(GoalReminderDays.Today, 21, 0, setMon, date: D(11, 9)), D(11, 10));
        Times("deleted: none", Rem(GoalReminderDays.EveryDay, 20, 0, setMon, deleted: setMon), Today);
        DateTimeOffset setEarly = new(2027, 3, 1, 12, 0, 0, TimeSpan.FromHours(-6));
        Times("Chicago: 2:30 AM on the spring-forward day moves to 3:00 AM", Rem(GoalReminderDays.EveryDay, 2, 30, setEarly), new DateOnly(2027, 3, 14), chicago: true);
        Times("Chicago: 1:30 AM on the fall-back day takes the first one", Rem(GoalReminderDays.EveryDay, 1, 30, setEarly), new DateOnly(2027, 11, 7), chicago: true);
        Times("Chicago: 8:00 PM in summer", Rem(GoalReminderDays.EveryDay, 20, 0, setEarly), new DateOnly(2027, 7, 1), chicago: true);

        // The nudge: a daily habit ticked Sun and Mon, Tuesday missed (dropped with yesterday), the next day, on track, paused.
        Goal nFloss = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, null, GoalUnit.YesNo), [Rule(GoalSourceType.Hand)], D(10, 1), id: 961, name: "Floss");
        List<GoalEntry> nTicks = [E(nFloss, D(11, 8), 1), E(nFloss, D(11, 9), 1)];
        void Nudge(string name, Goal goal, List<GoalEntry> entries, DateOnly today, GoalWeekStart weekStart = GoalWeekStart.Sunday)
        {
            GoalSourceData data = Data([], entries);
            GoalFixtures.Add("nudge", "AccountabiliBuddy.Core.Goals.GoalNudge.DroppedBehind", name, GoalFixtures.Input(goal, [], entries, today, weekStart),
                new JsonObject { ["dropped"] = GoalNudge.DroppedBehind(goal, data, today, weekStart) });
        }

        Nudge("dropped with yesterday (Tuesday missed)", nFloss, nTicks, Today);
        Nudge("still behind the next day: no new drop", nFloss, nTicks, Today.AddDays(1));
        Nudge("on track", nFloss, [.. nTicks, E(nFloss, D(11, 10), 1)], Today);
        Nudge("paused yesterday", nFloss with { Pauses = [new GoalPauseStretch(D(11, 10))] }, nTicks, Today);
        Goal nWeekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(10, 1), id: 962);
        Nudge("weekly time goal, nothing logged", nWeekly, [], Today);
        Nudge("weekly time goal, week start Monday", nWeekly, [E(nWeekly, D(11, 9), 60)], Today, GoalWeekStart.Monday);
        Nudge("goal made today", G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, null, GoalUnit.YesNo), [Rule(GoalSourceType.Hand)], Today, id: 963), [], Today);

        // Adjust the target: from the review's facts.
        void Adjust(string name, Goal goal, GoalReviewSuggestion suggestion)
        {
            GoalReviewAdjustment? adjustment = GoalReviewAdjustment.For(goal, suggestion, Today);
            GoalFixtures.Add("adjust", "AccountabiliBuddy.Core.Goals.GoalReviewAdjustment.For", name,
                new JsonObject { ["goal"] = GoalFixtures.Json(goal), ["today"] = GoalFixtures.Json(Today), ["suggestion"] = GoalFixtures.Json(suggestion) },
                adjustment is null ? null : new JsonObject
                {
                    ["targetDate"] = GoalFixtures.Json(adjustment.TargetDate), ["amount"] = adjustment.Amount, ["weeklyDays"] = adjustment.WeeklyDays,
                });
        }

        Goal aDated = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 15, GoalUnit.Minutes, TargetAmount: 3000, TargetDate: D(1, 31, 2027)), [Rule(GoalSourceType.Hand)], D(9, 1), id: 964);
        GoalReviewSuggestion aLate = new(GoalReviewChoice.Adjust, 0, 3, 0, null, 10, D(3, 3, 2027), false);
        GoalReviewSuggestion aBehind = new(GoalReviewChoice.Adjust, 2, 3, 2, null, 0.2, null, false);
        Adjust("late finish moves the date", aDated, aLate);
        Adjust("finish before the date: the daily amount drops to the pace (10 min)", aDated, aLate with { ProjectedFinish = D(1, 1, 2027) });
        Adjust("N of the period's days: one fewer", G(GoalKind.Habit, new GoalTarget(GoalPeriod.Week, 1, GoalUnit.YesNo, WeeklyDays: 3), [Rule(GoalSourceType.Hand)], D(9, 1), id: 965), aBehind);
        Goal aWeekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes), [Rule(GoalSourceType.Hand)], D(9, 1), id: 966);
        Adjust("weekly amount to the pace (31 a day: 215)", aWeekly, aBehind with { PacePerDay = 31 });
        Adjust("weekly amount, a half step rounds to even (32.5 a day: 227.5 / 5 = 45.5 steps)", aWeekly, aBehind with { PacePerDay = 32.5 });
        Adjust("pace covers the amount: none", aWeekly, aBehind with { PacePerDay = 50 });
        Adjust("a daily habit: none", nFloss, aBehind);
        Adjust("count per month, a tiny pace: one step", G(GoalKind.Amount, new GoalTarget(GoalPeriod.Month, 10, GoalUnit.Count), [Rule(GoalSourceType.Hand)], D(9, 1), id: 967), aBehind with { PacePerDay = 0.01 });
        Adjust("at most: none", G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.Hand)], D(9, 1), id: 968), aBehind with { PacePerDay = 30 });
        Adjust("no pace: none", aWeekly, aBehind with { PacePerDay = null });
    }

    // Consecutive solid cells before today, paused cells skipped (the strip's view of the streak).
    private static int SolidBeforeToday(IReadOnlyList<GoalStripCell> strip)
    {
        int count = 0;
        for (int i = strip.Count - 2; i >= 0; i--)
        {
            if (strip[i].Kind == GoalStripCellKind.Paused)
            {
                continue;
            }

            if (strip[i].Kind != GoalStripCellKind.Hit)
            {
                break;
            }

            count++;
        }

        return count;
    }}
