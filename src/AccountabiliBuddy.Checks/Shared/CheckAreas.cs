namespace AccountabiliBuddy.Checks.Shared;

/// <summary>
/// Every area, in the order they run. Most were recovered from the lost out-of-repo check programs (Nov 11-16) and ported to the current
/// Core; an area named twice gathers two classes under one name. <c>--area tasks</c> runs every "tasks-..." area.
/// </summary>
internal static class CheckAreas
{
    public static readonly IReadOnlyList<CheckArea> All =
    [
        // Tasks: the one task list, its migration from the old lists, merges, the store and the task actions.
        new("tasks-migration", TaskMigrationChecks.Run),
        new("tasks-merge", TaskFieldMergeChecks.Run),
        new("tasks-old-fields", OldTaskFieldsChecks.Run),
        new("tasks-store", TaskStoreRulesChecks.Run),
        new("tasks-undo", TaskUndoChecks.Run),
        new("tasks-history", TaskHistoryChecks.Run),
        new("tasks-untouched", UntouchedTaskChecks.Run),
        new("tasks-tidy-up", WeeklyTidyUpChecks.Run),
        new("tasks-views", TaskViewChecks.Run),
        new("tasks-search", TaskSearchChecks.Run),
        new("tasks-search", () => TaskSearchGrammarChecks.Run(CheckLog.Check)),
        new("tasks-title-help", TaskTitleHelpChecks.Run),
        new("tasks-bulk", TaskBulkChecks.Run),
        new("tasks-old-list-cleanup", OldListCleanupChecks.Run),
        new("tasks-edge-cases", TaskListEdgeCaseChecks.Run),
        new("tasks-reminders", TaskReminderChecks.Run),
        new("tasks-settle", TaskSettleAndStepChecks.Run),
        new("tasks-add", TaskAddChecks.Run),
        new("tasks-dialogs", TaskDialogRuleChecks.Run),
        new("tasks-toasts", TaskToastChecks.Run),
        new("tasks-labels", TaskLabelChecks.Run),
        new("tasks-device-only-labels", () => DeviceOnlyLabelChecks.Run(CheckLog.Check)),
        new("tasks-archive", () => ArchiveBuilderChecks.Run(CheckLog.Check)),
        new("tasks-archive", () => ArchiveNotesChecks.Run(CheckLog.Check)),
        new("tasks-goal-link", () => TaskGoalLinkChecks.Run(CheckLog.Check)),

        // Sessions: session actions, step away, side tasks, layout, notes, the group session across devices, lunch.
        new("sessions-actions", SessionActionChecks.Run),
        new("sessions-step-away", StepAwayChecks.Run),
        new("sessions-side-tasks", SideTaskTimerChecks.Run),
        new("sessions-layout", SessionLayoutChecks.Run),
        new("sessions-notes", () => SessionNoteChecks.Run(CheckLog.Check)),
        new("sessions-group", () => GroupSessionChecks.Run(CheckLog.Check)),
        new("sessions-lunch", () => LunchChecks.Run(CheckLog.Check)),
        new("sessions-lunch", () => LunchSplitChecks.Run(CheckLog.Check)),

        // Goals: JSON forward compatibility, the goal sync merge, derived values and history files, the screen-time source, the review.
        new("goals-json", GoalJsonForwardCompatChecks.Run),
        new("goals-sync", () => GoalSyncMergeChecks.Run(CheckLog.Check)),
        new("goals-sync", () => GoalWirePlusChecks.Run(CheckLog.Check)),
        new("goals-history", () => GoalHistoryChecks.Run(CheckLog.Check)),
        new("goals-history", () => GoalHistoryPruneChecks.Run(CheckLog.Check)),
        new("goals-screen-time", ScreenTimeSourceChecks.Run),
        new("goals-review", () => ReviewSnoozeChecks.Run(CheckLog.Check)),

        // Sync: receipts and the colour rule, the relay's rules, device roles.
        new("sync-receipts", () => SyncReceiptChecks.Run(CheckLog.Check)),
        new("sync-relay", () => RelayRulesChecks.Run(CheckLog.Check)),
        new("sync-device-roles", () => DeviceRoleChecks.Run(CheckLog.Check)),
    ];
}
