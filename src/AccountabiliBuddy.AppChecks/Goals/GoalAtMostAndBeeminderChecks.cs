using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using static AccountabiliBuddy.AppChecks.Goals.GoalsWorld;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// FX-C: (1) "at most" Time and Amount goals (daily, weekly) and (2) Beeminder readings against every goal kind: a hand entry of the day
/// wins, a Habit ticks on a Beeminder day value above 0 (or at the threshold or more), a Time goal reads it as minutes, an Amount goal as
/// before. Every expected value is stated by hand; the snapshots go into the shared "days" fixture file for the phone's twin.
/// </summary>
internal static class GoalAtMostAndBeeminderChecks
{
    private static void Snap(string name, Goal goal, IReadOnlyList<GoalEntry> entries, DateOnly? today = null)
    {
        DateOnly day = today ?? Today;
        GoalSourceData data = Data([], entries, true);
        GoalFixtures.Add("days", "AccountabiliBuddy.Core.Goals (GoalCounting, GoalStatus, GoalStreak, GoalStrip14, GoalAge, GoalHeat, GoalWhatItTakes, GoalReviewSuggestion)", name,
            GoalFixtures.Input(goal, [], entries, day, GoalWeekStart.Sunday, true),
            GoalFixtures.Snapshot(goal, data, day, GoalWeekStart.Sunday, day.AddDays(-13)));
    }

    private static bool GoalTexts_TickedByBeeminder(GoalDayState state) => state.Hit && !state.ByHand && state.Beeminder is not null && state.Minutes < 15;

    private static GoalSourceRule Bee() => new(NextId(), GoalSourceType.Beeminder, BeeminderSlug: "fxc", BeeminderDirection: GoalBeeminderDirection.Both);

    public static void Run(Action<string, bool, string?> check)
    {
        void Check(string name, bool ok, string? detail = null) => check("fxc: " + name, ok, detail);
        GoalDayState Day(Goal goal, IReadOnlyList<GoalEntry> entries, DateOnly day) => GoalCounting.Day(goal, Data([], entries), day, Today);

        // ---- 1. at most, daily Time goal (60 min)
        Goal limit = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 60, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.Hand)], D(11, 1), id: 900, name: "Limit");
        List<GoalEntry> under = [E(limit, Today, 45), E(limit, D(11, 10), 50), E(limit, D(11, 9), 70), E(limit, D(11, 8), 60)];
        GoalDayState todayUnder = Day(limit, under, Today);
        Check("at most/today under the limit is in progress, nothing to go", todayUnder.Status == GoalDayStatus.InProgress && !todayUnder.Hit && todayUnder.Short == 0, $"{todayUnder.Status} {todayUnder.Short}");
        Check("at most/a past day under the limit counts", Day(limit, under, D(11, 10)).Hit);
        GoalDayState overPast = Day(limit, under, D(11, 9));
        Check("at most/a past day over the limit is Not counted, 10 over", overPast.Status == GoalDayStatus.NotCounted && !overPast.Hit && overPast.Short == 10, $"{overPast.Status} {overPast.Short}");
        Check("at most/a past day exactly at the limit counts", Day(limit, under, D(11, 8)).Hit);
        Snap("fxc: at most daily, today 45 of 60, past days 50 / 70 / 60", limit, under);

        List<GoalEntry> overToday = [E(limit, Today, 70), E(limit, D(11, 10), 20)];
        GoalDayState todayOver = Day(limit, overToday, Today);
        Check("at most/today over the limit is Not counted, 10 over", todayOver.Status == GoalDayStatus.NotCounted && todayOver.Short == 10, $"{todayOver.Status} {todayOver.Short}");
        Snap("fxc: at most daily, today 70 of 60", limit, overToday);

        List<GoalEntry> atLimit = [E(limit, Today, 60)];
        Check("at most/today exactly at the limit is still in progress", Day(limit, atLimit, Today).Status == GoalDayStatus.InProgress);
        Snap("fxc: at most daily, today exactly 60 of 60", limit, atLimit);
        Snap("fxc: at most daily, nothing yet today", limit, []);

        // ---- 1b. at most, daily Amount goal (3 a day)
        Goal coffees = G(GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 3, GoalUnit.Count, GoalDirection.AtMost), [Rule(GoalSourceType.Hand)], D(11, 1), id: 901, name: "Coffees");
        List<GoalEntry> cups = [E(coffees, Today, 2), E(coffees, D(11, 10), 4), E(coffees, D(11, 9), 3)];
        Check("at most/amount: 4 of 3 is over by 1", Day(coffees, cups, D(11, 10)).Short == 1 && Day(coffees, cups, D(11, 10)).Status == GoalDayStatus.NotCounted);
        Check("at most/amount: today 2 of 3 is in progress", Day(coffees, cups, Today).Status == GoalDayStatus.InProgress);
        Snap("fxc: at most amount daily, today 2 of 3, past 4 and 3", coffees, cups);

        // ---- 1c. at most, weekly Time goal (300 min a week)
        Goal weekly = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.Hand)], D(10, 1), id: 902, name: "Weekly limit");
        List<GoalEntry> week = [E(weekly, Today, 40), E(weekly, D(11, 10), 120), E(weekly, D(11, 9), 100), E(weekly, D(11, 8), 50)];
        GoalPeriodResult period = GoalStatus.Period(weekly, Data([], week), GoalPeriods.WeekOf(Today, GoalWeekStart.Sunday), Today);
        Check("at most/weekly: 310 used of 300 is over (not met)", !period.Met && period.Progress == 310, $"{period.Met} {period.Progress}");
        Snap("fxc: at most weekly 300, week so far 310", weekly, week);
        Snap("fxc: at most weekly 300, week so far 40", weekly, [E(weekly, Today, 40)]);

        Snap("fxc: at most amount daily, nothing logged", coffees, []);

        // ---- 1d. a limit made mid-week: the cap is prorated by the live days (300 x 6 / 7 = 257.1), and "left" follows it
        Goal midWeek = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 300, GoalUnit.Minutes, GoalDirection.AtMost), [Rule(GoalSourceType.Hand)], D(11, 9), id: 903, name: "Mid-week limit");
        List<GoalEntry> midEntries = [E(midWeek, Today, 150), E(midWeek, D(11, 10), 120)];
        GoalPeriodResult midPeriod = GoalStatus.Period(midWeek, Data([], midEntries), GoalPeriods.WeekOf(Today, GoalWeekStart.Sunday), Today);
        Check("at most/mid-week: 270 used against a prorated cap of 257.1 is over", !midPeriod.Met && Math.Abs(midPeriod.Required - 300.0 * 6 / 7) < 1e-9, $"{midPeriod.Met} {midPeriod.Required}");
        Snap("fxc: at most weekly 300 made on Monday, 270 used (prorated cap 257)", midWeek, midEntries);

        // ---- 1e. an at-most goal on some days of the week: a day over reads as over, never "short"
        Goal someDays = G(GoalKind.Time, new GoalTarget(GoalPeriod.Week, 60, GoalUnit.Minutes, GoalDirection.AtMost, WeeklyDays: 5), [Rule(GoalSourceType.Hand)], D(10, 1), id: 904, name: "Some days limit");
        List<GoalEntry> someEntries = [E(someDays, D(11, 6), 70), E(someDays, D(11, 10), 30), E(someDays, Today, 20)];
        Check("at most/on 5 days: a day over its 60 is Not counted, 10 over", Day(someDays, someEntries, D(11, 6)).Status == GoalDayStatus.NotCounted && Day(someDays, someEntries, D(11, 6)).Short == 10);
        Snap("fxc: at most 60 min on 5 days a week", someDays, someEntries);

        // ---- 2. Beeminder readings against every kind
        // Time (30 min a day): a reading counts as minutes; a hand entry of the day wins.
        Goal time = G(GoalKind.Time, new GoalTarget(GoalPeriod.Day, 30, GoalUnit.Minutes), [Rule(GoalSourceType.Hand), Bee()], D(11, 1), id: 910, name: "Time + Beeminder");
        List<GoalEntry> timeEntries =
        [
            E(time, D(11, 10), 40, GoalEntrySource.Beeminder),
            E(time, D(11, 9), 40, GoalEntrySource.Beeminder), E(time, D(11, 9), 10),
            E(time, D(11, 8), 20, GoalEntrySource.Beeminder), E(time, D(11, 8), 35),
            E(time, D(11, 7), 25, GoalEntrySource.Beeminder),
            E(time, D(11, 6), 40, GoalEntrySource.Beeminder), E(time, D(11, 6), 0),
        ];
        Check("beeminder/time: a reading alone counts as minutes", Day(time, timeEntries, D(11, 10)).Value == 40 && Day(time, timeEntries, D(11, 10)).Hit);
        GoalDayState handLower = Day(time, timeEntries, D(11, 9));
        Check("beeminder/time: a hand entry wins over a bigger reading (10, not 50)", handLower.Value == 10 && handLower.Status == GoalDayStatus.NotCounted && handLower.Short == 20, $"{handLower.Value} {handLower.Status} {handLower.Short}");
        Check("beeminder/time: a hand entry wins over a smaller reading (35, not 55)", Day(time, timeEntries, D(11, 8)).Value == 35);
        Check("beeminder/time: a reading under the goal is not counted", Day(time, timeEntries, D(11, 7)).Value == 25 && !Day(time, timeEntries, D(11, 7)).Hit);
        GoalDayState zeroHand = Day(time, timeEntries, D(11, 6));
        Check("beeminder/time: a hand 0 is no value to replace the reading with (40 stays)", zeroHand.Value == 40 && zeroHand.Hit && !zeroHand.ByHand, $"{zeroHand.Value} {zeroHand.ByHand}");
        Check("beeminder/time: the source line drops Beeminder when a hand value won, keeps it otherwise",
            !handLower.Sources.Contains(GoalSourceType.Beeminder) && handLower.Sources.Contains(GoalSourceType.Hand) && Day(time, timeEntries, D(11, 10)).Sources.Contains(GoalSourceType.Beeminder));
        Check("beeminder/time: the day keeps the reading for the caption", handLower.Beeminder == 40 && Day(time, timeEntries, Today).Beeminder is null);
        Snap("fxc: beeminder on a time goal (reading alone / hand wins / reading under / hand 0)", time, timeEntries);

        // Habit with no threshold: a day value above 0 ticks it; the hand decision still wins either way.
        Goal habit = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.Hand), Bee()], D(11, 1), id: 911, name: "Habit + Beeminder");
        List<GoalEntry> habitEntries =
        [
            E(habit, D(11, 10), 5, GoalEntrySource.Beeminder),
            E(habit, D(11, 9), 0, GoalEntrySource.Beeminder),
            E(habit, D(11, 8), 3, GoalEntrySource.Beeminder), E(habit, D(11, 8), 0),
            E(habit, D(11, 7), 0, GoalEntrySource.Beeminder), E(habit, D(11, 7), 1),
            E(habit, Today, 2, GoalEntrySource.Beeminder),
        ];
        Check("beeminder/habit: a day value above 0 ticks the day (itself)", Day(habit, habitEntries, D(11, 10)).Hit && Day(habit, habitEntries, D(11, 10)).Status == GoalDayStatus.CountedTickedItself);
        Check("beeminder/habit: a day value of 0 does not", !Day(habit, habitEntries, D(11, 9)).Hit);
        Check("beeminder/habit: an explicit hand untick wins over the reading", !Day(habit, habitEntries, D(11, 8)).Hit);
        Check("beeminder/habit: a hand tick wins over a 0 reading", Day(habit, habitEntries, D(11, 7)).Hit && Day(habit, habitEntries, D(11, 7)).Status == GoalDayStatus.Counted);
        Check("beeminder/habit: today ticks too", Day(habit, habitEntries, Today).Hit);
        Snap("fxc: beeminder on a habit without a threshold", habit, habitEntries);

        // Habit with a 15 minute threshold (its focus rule): the reading must reach it.
        Goal habitBar = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 15), Bee()], D(11, 1), id: 912, name: "Habit threshold + Beeminder");
        List<GoalEntry> barEntries =
        [
            E(habitBar, D(11, 10), 20, GoalEntrySource.Beeminder),
            E(habitBar, D(11, 9), 10, GoalEntrySource.Beeminder),
            E(habitBar, D(11, 8), 15, GoalEntrySource.Beeminder),
            E(habitBar, D(11, 7), 20, GoalEntrySource.Beeminder), E(habitBar, D(11, 7), 0),
            E(habitBar, D(11, 6), 20, GoalEntrySource.Beeminder),
            E(habitBar, Today, 20, GoalEntrySource.Beeminder),
        ];
        Check("beeminder/habit threshold: 20 of 15 ticks", Day(habitBar, barEntries, D(11, 10)).Hit);
        Check("beeminder/habit threshold: 10 of 15 does not", !Day(habitBar, barEntries, D(11, 9)).Hit);
        Check("beeminder/habit threshold: exactly 15 ticks", Day(habitBar, barEntries, D(11, 8)).Hit);
        Check("beeminder/habit threshold: a hand untick wins", !Day(habitBar, barEntries, D(11, 7)).Hit);
        Check("beeminder/habit threshold: a tick from Beeminder is not a hand tick", GoalTexts_TickedByBeeminder(Day(habitBar, barEntries, Today)));
        Snap("fxc: beeminder on a habit with a 15 min threshold", habitBar, barEntries);

        // The review: a habit whose Beeminder values sit below its threshold is active, so no Pause for 3 quiet weeks.
        Goal habitLow = G(GoalKind.Habit, new GoalTarget(GoalPeriod.Day, 1, GoalUnit.YesNo), [Rule(GoalSourceType.FocusLabel, label: "Spanish", threshold: 15), Bee()], D(9, 1), id: 915, name: "Habit threshold, low Beeminder");
        List<GoalEntry> lowDays = Range(Today.AddDays(-25), Today.AddDays(-1)).Select(day => E(habitLow, day, 5, GoalEntrySource.Beeminder)).ToList();
        GoalReviewSuggestion lowReview = GoalReviewSuggestion.For(habitLow, Data([], lowDays), Today, GoalWeekStart.Sunday);
        Check("beeminder/review: Beeminder values under the threshold are activity (not quiet, no Pause)", !lowReview.Quiet && lowReview.Choice != GoalReviewChoice.Pause, $"{lowReview.Quiet} {lowReview.Choice}");
        Snap("fxc: habit with a threshold, Beeminder under it for 25 days", habitLow, lowDays);

        // Amount: as before (the latest hand edit, else the first reading).
        Goal amount = G(GoalKind.Amount, new GoalTarget(GoalPeriod.Day, 10, GoalUnit.Count), [Rule(GoalSourceType.Hand), Bee()], D(11, 1), id: 913, name: "Amount + Beeminder");
        List<GoalEntry> amountEntries =
        [
            E(amount, D(11, 10), 12, GoalEntrySource.Beeminder),
            E(amount, D(11, 9), 12, GoalEntrySource.Beeminder), E(amount, D(11, 9), 4),
        ];
        Check("beeminder/amount: a reading is the day's value", Day(amount, amountEntries, D(11, 10)).Value == 12);
        Check("beeminder/amount: a hand edit wins", Day(amount, amountEntries, D(11, 9)).Value == 4);
        Snap("fxc: beeminder on an amount goal", amount, amountEntries);

        // Milestone: the hand count wins; without one the reading is the day's count.
        Goal milestone = G(GoalKind.Milestone, new GoalTarget(GoalPeriod.Day, null, GoalUnit.Count, GoalDirection.AtLeast, 20), [Rule(GoalSourceType.Hand), Bee()], D(11, 1), id: 914, name: "Milestone + Beeminder");
        List<GoalEntry> milestoneEntries =
        [
            E(milestone, D(11, 10), 3, GoalEntrySource.Beeminder),
            E(milestone, D(11, 9), 3, GoalEntrySource.Beeminder), E(milestone, D(11, 9), 1),
            E(milestone, D(11, 8), 2), E(milestone, D(11, 8), 2),
            E(milestone, D(11, 7), 3, GoalEntrySource.Beeminder), E(milestone, D(11, 7), 0),
        ];
        Check("beeminder/milestone: a reading is the day's count", Day(milestone, milestoneEntries, D(11, 10)).Value == 3);
        Check("beeminder/milestone: the hand entries win and add up", Day(milestone, milestoneEntries, D(11, 9)).Value == 1 && Day(milestone, milestoneEntries, D(11, 8)).Value == 4);
        Check("beeminder/milestone: a hand 0 is no count to replace the reading with (3 stays)", Day(milestone, milestoneEntries, D(11, 7)).Value == 3);
        Snap("fxc: beeminder on a milestone goal", milestone, milestoneEntries);
    }
}
