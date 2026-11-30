using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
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

        // Sync: troubleshooting (the board, send again, the log and report), the Android device roles.
        new("sync-troubleshooting", () => SyncTroubleshootingChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("sync-android-device-roles", () => AndroidDeviceRoleChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // Lunch on the PC: the fast poll and sync log, the per-mode discard setting, Count it or Discard it.
        new("lunch-polling", () => LunchPollingAndSyncLogChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("lunch-discard-setting", () => LunchDiscardSettingChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("lunch-count-or-discard", () => LunchCountOrDiscardChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // Goals on the PC: sync wiring, the shared history files, the task goal link store, the history folder, the screen-time source, the Beeminder chip, the steps tiles.
        new("goals-sync-wiring", () => GoalSyncWiringChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-history-files", () => GoalHistoryFilesChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-history-files-fixes", () => GoalHistoryFilesFixChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-task-link-store", () => TaskGoalLinkStoreChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-history-folder", () => GoalHistoryFolderChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-screen-time-source", () => ScreenTimeSourceAppChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-beeminder-chip", () => BeeminderChipAndRoadChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("goals-steps-tiles", () => StepsTilesChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // Archive: other PCs' tasks, the session notes synced between devices, the synced notes and Recently deleted.
        new("archive-other-pc-tasks", () => ArchiveOtherPcTasksChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("archive-session-notes-sync", () => ArchiveSessionNotesSyncChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("archive-synced-notes", () => ArchiveSyncedNotesChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // Device-only labels and tags on the PC's screens.
        new("labels-device-only-store", () => DeviceOnlyLabelStoreChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("labels-device-only-screens", () => DeviceOnlyLabelScreenChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // Today parts, the search hint, another device's session.
        new("today-parts", () => TodayPartsChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),
        new("tasks-search-hint", () => TaskSearchHintChecks.Run(CheckLog.Check)),
        new("sync-phone-session-overlap", () => PhoneSessionOverlapChecks.Run(CheckLog.Check)),
        new("sync-other-device-session", () => OtherDeviceSessionChecks.RunAsync(CheckLog.Check).GetAwaiter().GetResult()),

        // App views and services over a throwaway database (the recovered main App check program), by subject.
        new("tasks-side-task-setting", () => SideTaskSettingChecks.RunAsync().GetAwaiter().GetResult()),
        new("tasks-session-end-and-settings", () => TaskSessionEndAndSettingsChecks.RunAsync().GetAwaiter().GetResult()),
        new("tasks-labels-and-reminder-settings", () => TaskLabelsAndReminderSettingsChecks.RunAsync().GetAwaiter().GetResult()),
        new("shell-theme-and-noise-volume", () => ThemeAndNoiseVolumeChecks.RunAsync().GetAwaiter().GetResult()),
        new("shell-styles-and-page-menus", () => SharedStylesAndPageMenusChecks.RunAsync().GetAwaiter().GetResult()),
        new("today-layout-and-menus", () => TodayLayoutAndMenusChecks.RunAsync().GetAwaiter().GetResult()),
        new("tasks-today-strip-and-columns", () => TasksTodayStripAndColumnsChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-store-and-lowering", () => GoalsStoreAndLoweringChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-page", () => GoalsPageChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-menu-and-editor", () => GoalMenuAndEditorChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-reminders-and-weekly-review", () => GoalRemindersAndWeeklyReviewChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-review-fixes", () => GoalsReviewFixesChecks.RunAsync().GetAwaiter().GetResult()),
        new("shell-title-bar-and-back-forward", () => TitleBarAndBackForwardChecks.RunAsync().GetAwaiter().GetResult()),
        new("today-rows-add-box-and-history", () => TodayRowsAddBoxAndHistoryChecks.RunAsync().GetAwaiter().GetResult()),
        new("tasks-shelf-columns-page", () => ShelfColumnsPageChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-beeminder-datapoints", () => BeeminderDatapointsChecks.RunAsync().GetAwaiter().GetResult()),
        new("goals-store-forward-compat", () => GoalsStoreForwardCompatChecks.RunAsync().GetAwaiter().GetResult()),
    ];
}
