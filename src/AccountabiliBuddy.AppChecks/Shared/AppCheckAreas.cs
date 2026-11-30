using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.Checks.Shared;

namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// Every App area, in the order they run (recovered from the lost out-of-repo App check programs and ported to the current App).
/// Most areas make their own throwaway database inside the run's temp data folder (see <see cref="DataDirGuard"/>).
/// </summary>
internal static class AppCheckAreas
{
    public static readonly IReadOnlyList<CheckArea> All =
    [
        // Settings: the account's Tasks settings in sync.
        new("settings-account", () => TaskAccountSettingsChecks.RunAsync().GetAwaiter().GetResult()),

        // Calendar: the task export to Google Calendar (ADR 78).
        new("calendar-export", () => TaskCalendarExportChecks.RunAsync().GetAwaiter().GetResult()),

        // Goals: the goals model and maths (Core), its parity cases for the phone, the task goal link, at-most goals and Beeminder readings.
        new("goals-maths", GoalMathsChecks.Run),
        new("goals-parity", () => GoalParityChecks.Run(GoalsWorld.Report)),
        new("goals-task-links", () => GoalTaskLinkMathsChecks.Run(GoalsWorld.Report)),
        new("goals-at-most-beeminder", () => GoalAtMostAndBeeminderChecks.Run(GoalsWorld.Report)),
    ];
}
