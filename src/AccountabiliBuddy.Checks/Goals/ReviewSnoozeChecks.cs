using AccountabiliBuddy.Core.Goals;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>FX-B (Core): the weekly review's snooze ends at 9:00 AM local (Q548); stated by hand, in a fixed zone.</summary>
internal static class ReviewSnoozeChecks
{
    public static void Run(Action<string, bool, string> report)
    {
        void check(string name, bool ok, string detail = "") => report(name, ok, detail);
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("fxb", TimeSpan.FromHours(-5), "fxb", "fxb");
        DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 11, day, hour, minute, 0, TimeSpan.FromHours(-5));
        // Sunday Nov 15 6:00 PM is the review's due moment; the snooze is made at 7:30 PM the same day.
        DateTimeOffset due = At(15, 18);
        DateTimeOffset now = At(15, 19, 30);

        check("fxb/snooze: AB, 1 day: 9:00 AM tomorrow", GoalReviewSnooze.Until(false, due, now, 1, zone) == At(16, 9), GoalReviewSnooze.Until(false, due, now, 1, zone).ToString());
        check("fxb/snooze: AB, 2 days: 9:00 AM in two days", GoalReviewSnooze.Until(false, due, now, 2, zone) == At(17, 9));
        check("fxb/snooze: AB after midnight counts from the new day", GoalReviewSnooze.Until(false, due, At(16, 0, 30), 1, zone) == At(17, 9));
        check("fxb/snooze: AB made at 8:00 AM still goes to tomorrow's 9:00 AM, not today's", GoalReviewSnooze.Until(false, due, At(15, 8), 1, zone) == At(16, 9));
        check("fxb/snooze: PB: 9:00 AM on next week's review day", GoalReviewSnooze.Until(true, due, now, 1, zone) == At(22, 9));
        check("fxb/snooze: PB ignores the AB days choice", GoalReviewSnooze.Until(true, due, now, 2, zone) == At(22, 9));
    }
}
