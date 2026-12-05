namespace AccountabiliBuddy.App.Services.Setup;

/// <summary>
/// Every feature a user may need to set up after an upgrade (project rule: a new or reworked feature that needs
/// setting up gets an entry here with the version it arrives in, its "set up?" check and its assistant page). The
/// migration assistant (5 taps on the About logo; a quiet Today card after an upgrade) runs the pages of the ones not
/// set up yet.
/// </summary>
public static class SetupFeatures
{
    /// <summary>The Tasks redesign's entry (its page leads to the view chooser).</summary>
    public const string TasksRedesignId = "tasks.redesign";

    /// <summary>Round 2 R5: the Goals page's entry.</summary>
    public const string GoalsId = "goals.page";

    /// <summary>ADR 93: label categories (its page suggests them from shared name prefixes; answering it marks it dealt with on this PC).</summary>
    public const string LabelCategoriesId = "labels.categories";

    /// <summary>ADR 94: come-backs and session notes are To sort tasks now (an information page; Got it marks it dealt with on this PC).</summary>
    public const string NotesToSortId = "tasks.notesToSort";

    /// <summary>Item 40: say the headphones' name before auto-play (its page turns it on; Next marks it dealt with on this PC).</summary>
    public const string HeadphoneNameId = "headphones.sayName";

    public static IReadOnlyList<SetupFeature> All(ColdTurkeyKeysService keys, ColdTurkeyService coldTurkey, Sync.SyncSettingsService sync,
        ConfigurationService configuration, StartNudgeService startNudge, DpAssistantService dpAssistant, Theming.AppTheme appearance,
        SessionTasksService tasks, PlanHelperDismissals planHelper, OverlaySettingsService overlay, CalendarOverlayStore calendarOverlay, QuitGuardService quitGuard,
        ShutdownService shutdown, GuidanceModeService guidance, Tasks.TaskStore taskStore, Tasks.TaskAccountSettingsService taskAccount,
        Tasks.TaskCalendarExportService? taskExport, Tasks.TaskReminderSettingsService? taskReminderSettings, Func<bool> hasPhones,
        Goals.GoalsService? goals = null, Today.TodayLayoutService? todayLayout = null, Sync.DeviceRolesService? deviceRoles = null,
        HeadphoneAutoPlayService? headphones = null) => new[]
    {
        // Item 40: say "Noise on <name>" before auto-play. Offered once "Play when headphones connect" is set up (wired, or Bluetooth with
        // devices chosen); set up when the switch is on, or once its page was seen (Next marks it dealt with on this PC, setup.features).
        new SetupFeature(
            HeadphoneNameId, "0.1.165",
            "Say the headphones' name before the noise starts",
            "When your focus headphones connect, the PC can say \"Noise on Pixel Buds\" in them before the noise starts, with a voice installed on this PC.",
            IsRelevant: () => headphones is { Current.IsOn: true },
            IsSetUp: () => headphones is null || headphones.AnnouncesNameInEitherMode(),
            Step: ViewModels.AssistantStep.HeadphoneName),
        // ADR 94: come-backs and session notes are To sort tasks (notes are converted by themselves, nothing to do). Only with the task list in
        // use; Got it marks the page dealt with on this PC (setup.features), so it is never set up otherwise.
        new SetupFeature(
            NotesToSortId, "0.1.152",
            "Come-backs and session notes are now in To sort",
            "Come-backs and the lines you type in Focus mode are now To sort tasks, sorted like everything else. Notes kept before this version were moved there for you; a session's review still lists what you jotted.",
            IsRelevant: () => taskStore.IsActive,
            IsSetUp: () => false,
            Step: ViewModels.AssistantStep.NotesToSort),
        // ADR 93: labels get categories. Offered only while some labels share a name prefix (there is something to suggest); set up once a
        // category exists (made here or on any device). Answering the page (Create or Not now) marks it dealt with on this PC (setup.features).
        new SetupFeature(
            LabelCategoriesId, "0.1.152",
            "Labels: categories with an icon",
            "Put your labels under categories such as Work or Personal, each with an icon, on all your devices. Labels that share a name prefix (\"Work - AI\", \"Work - Ops\") are suggested as a category; nothing is grouped until you create it.",
            IsRelevant: () => Tasks.LabelGroupSetupService.HasSuggestions(taskStore),
            IsSetUp: () => Tasks.LabelGroupSetupService.HasGroups(taskStore),
            Step: ViewModels.AssistantStep.LabelCategories),
        // SR1-P1 (ADR 90): which Android device is the main phone, a tablet or another device. Offered only when the group has two or more Android
        // devices; set up once every one of them has a role (a change that still waits counts).
        new SetupFeature(
            "devices.roles", "0.1.137",
            "Android devices: which is your main phone",
            "Tell AB which Android device is your main phone, which is a tablet and which is something else. Only the main phone counts your steps and sleep and feeds this PC's alarm, bedtime and wake estimate. A role never changes a device's own guards.",
            IsRelevant: () => deviceRoles is { AndroidCount: >= 2 },
            IsSetUp: () => deviceRoles is null || deviceRoles.IsSetUp,
            Step: ViewModels.AssistantStep.DeviceRoles),
        // TD1: Today's parts can all be hidden, More today has a Show / Hide choice, steps moved to Goals. Set up once the one-time steps
        // card has been dealt with (a goal added, dismissed, or it never applied); the page explains the rest.
        new SetupFeature(
            "today.choices", "0.1.134",
            "Today: hide what you don't use, steps live in Goals",
            "Hide any part of Today (the session card, This session, each sidebar part) in either layout, show or hide the More today card, and track daily steps with a Steps goal instead of a Today card. Ending a session stays in the title bar.",
            IsRelevant: () => todayLayout is not null,
            IsSetUp: () => todayLayout is null || todayLayout.Current.StepsMovedNote != Today.StepsMovedNote.Show,
            Step: ViewModels.AssistantStep.TodayChoices),
        // Round 2 R5 (Q440): the Goals page. Set up once the weekly review's settings were saved (Settings › Goals, or this page's Next).
        new SetupFeature(
            GoalsId, "0.1.131",
            "Goals: more than one, with a weekly review",
            "Keep several goals in areas, counted from focus, ticks, logs and your calendar. Deep work, your daily focus goal, is built in. Pick the day a short weekly review goes through them.",
            IsRelevant: () => goals is { Store.IsReady: true },
            IsSetUp: () => goals?.Store.PageSettings.Review is not null,
            Step: ViewModels.AssistantStep.GoalsIntro),
        // ADR 76: the Tasks redesign (Phase 8). Its page is an introduction; "where your Tasks view comes from" follows it (set up once a
        // default view was chosen for the account, on any device).
        new SetupFeature(
            TasksRedesignId, "0.1.131",
            "Tasks: one list with Today and the Shelf",
            "Today holds This session, Queued and Finished today; the Shelf holds To sort, Next and Later with saved views. Labels, #tags, steps, reminders and a weekly tidy-up. Your open tasks from the earlier version wait in To sort, so you sort them once. Pick where your Tasks view comes from: a backup file from this PC, the copy stored in your account, or a fresh start.",
            IsRelevant: () => taskStore.IsActive,
            IsSetUp: () => Core.Tasks.TaskAccountSettingsEdits.IsChosen(taskAccount.Current.DefaultViewStamp),
            Step: ViewModels.AssistantStep.TasksRedesign),
        // 13s: which devices ring for task reminders, the account's list (only phones can be turned off, so only with a phone linked).
        new SetupFeature(
            "tasks.ringDevices", "0.1.131",
            "Task reminders: which devices ring",
            "Task reminders ring on this PC and on the phones you leave on, for your whole account. Each label can ring on fewer devices.",
            IsRelevant: () => taskStore.IsActive && hasPhones(),
            IsSetUp: () => Core.Tasks.TaskAccountSettingsEdits.IsChosen(taskAccount.Current.RingOnStamp),
            Step: ViewModels.AssistantStep.TaskRingDevices),
        // ADR 78: task reminders to Google Calendar need one more OK from Google on installs that connected Google before.
        new SetupFeature(
            "tasks.calendarExport", "0.1.131",
            "Task reminders in Google Calendar",
            "Tasks with a reminder or a due date can go to an \"AB Reminders\" calendar of the app's own (title and times only). Google needs one more OK for it, or choose Nowhere.",
            IsRelevant: () => taskStore.IsActive && taskExport?.ExportAccountName is not null,
            IsSetUp: () => taskExport is null || taskExport.IsAllowed
                || taskReminderSettings?.Current.NewRemindersTo == Core.Tasks.TaskCalendarDestination.Nowhere,
            Step: ViewModels.AssistantStep.TaskCalendarExport),
        new SetupFeature(
            "guidance.mode", "0.1.129",
            "ProductaBuddy: a companion without the guarding",
            "Keep sessions, your day, tasks, stats, sounds and your Cold Turkey and Curbox blocks, with nothing watching your screens or nudging you, on all your devices. Or stay with AccountabiliBuddy as it is.",
            IsRelevant: () => true,
            IsSetUp: () => guidance.IsSetUp,
            Step: ViewModels.AssistantStep.Guidance),
        new SetupFeature(
            "shutdown.routine", "0.1.126",
            "Shutdown routine: wrap up the day, then \"Work over for today\"",
            "A short optional flow on Today when work ends or when you press Start shutdown: empty your capture, sort unfinished tasks, look ahead, plan tomorrow, review the day. Every step can be skipped and nothing is locked.",
            IsRelevant: () => true,
            IsSetUp: () => shutdown.HasBeenConfigured,
            Step: ViewModels.AssistantStep.ShutdownRoutine),
        new SetupFeature(
            "quit.safeguard", "0.1.124",
            $"Quit safeguard: stop {AppBrand.Name} being closed when it matters",
            "Refuses the tray's Quit during the parts of your day you pick, during a session or all the time, and brings the app back if it's ended from Task Manager then.",
            IsRelevant: () => true,
            IsSetUp: () => quitGuard.Current.On,
            Step: ViewModels.AssistantStep.QuitSafeguard),
        new SetupFeature(
            "coldturkey.keys", "0.1.106",
            $"Cold Turkey: let {AppBrand.Name} hold the keys",
            "Locks the Cold Turkey blocks you pick during focus sessions, Pre-Work and work hours, with a spare key for emergencies.",
            IsRelevant: () => coldTurkey.Blocks is not null,
            IsSetUp: () => keys.Held.Count > 0 && keys.HasSpareKey,
            Step: ViewModels.AssistantStep.ColdTurkeyKeys),
        new SetupFeature(
            "sync.relay", "0.1.111",
            "Own relay: sync through your own server",
            "Syncs your devices through a small relay you run, with changes arriving in about a second and no Google account.",
            IsRelevant: () => true,
            IsSetUp: () => sync.Current.RelayOn && !string.IsNullOrWhiteSpace(sync.Current.RelayUrl),
            Step: ViewModels.AssistantStep.OwnRelay),
        new SetupFeature(
            "dayplan.modes", "0.1.111",
            "Day plan modes: a work window, a budget of hours, alternating weeks",
            "Describes your workdays as just a work window or a number of productive hours instead of a full timeline, with free days and week A / week B.",
            IsRelevant: () => true,
            IsSetUp: () => configuration.Current.DayPlan is { } plan
                && (plan.Cycle.Weeks.Count > 1 || plan.Templates.Any(template => template.Template.Mode != Core.Domain.DayMode.Schedule || template.Template.WorkWindow is not null)),
            Step: ViewModels.AssistantStep.Workdays),
        new SetupFeature(
            "startofday.assistant", "0.1.111",
            "Start-of-day assistant: hours, first tasks, start",
            "On your first arrival of a workday, asks how many hours you hope to get done, what's first, and starts your session.",
            IsRelevant: () => startNudge.Settings.On,
            IsSetUp: () => startNudge.AssistantSeen,
            Step: ViewModels.AssistantStep.StartOfDay),
        new SetupFeature(
            "dayplan.assistant", "0.1.112",
            "Setup DP Assistant: your day plan, step by step",
            "A button at the top right of the Plan page (also in Settings › Setup) that sets up workdays, work time, deep work goal, lunch, sleep and weeks with sensible defaults, then shows how the buddy will behave before it saves.",
            IsRelevant: () => true,
            IsSetUp: () => dpAssistant.HasRun,
            Step: ViewModels.AssistantStep.DpAssistant),
        new SetupFeature(
            "tasks.details", "0.1.114",
            "Tasks: estimates, notes, a Later list, Put in plan",
            "Give a task an estimate and a private note, move it to Later, or put it in the plan for a coming part of your day, all on the Tasks page. Notes stay sealed and sync only between your devices.",
            IsRelevant: () => true,
            IsSetUp: () => tasks.UsesTaskDetails,
            Step: ViewModels.AssistantStep.Tasks),
        new SetupFeature(
            "plan.helper", "0.1.114",
            "Plan helper: suggestions on the Plan page",
            "Tells you when a coming day's calendar covers most of its work, when today's goal no longer fits the work time left, or when a day next week has no day type, and can move the work for you the way you would by hand.",
            IsRelevant: () => true,
            IsSetUp: () => planHelper.HasUsed,
            Step: ViewModels.AssistantStep.PlanHelper),
        new SetupFeature(
            "appearance.themes", "0.1.114",
            "Appearance: three themes, light and dark on a schedule",
            "Pick Instrument, Night Desk or Paper, and have the app go dark at a time you set or after sunset, with a place that stays on this PC.",
            IsRelevant: () => true,
            IsSetUp: () => appearance.HasPickedTheme,
            Step: ViewModels.AssistantStep.Appearance),
        new SetupFeature(
            "overlay.taskbar", "0.1.116",
            "Overlay: docked over the taskbar",
            "The on-screen timer sits over the taskbar next to the tray, follows the taskbar when it hides or moves, and shows a corner clock over full-screen apps. Pick where it lives, its size and what it shows in Settings.",
            IsRelevant: () => true,
            IsSetUp: () => overlay.HasChosenPlacement,
            Step: ViewModels.AssistantStep.OverlayTaskbar),
        new SetupFeature(
            "panel.ctrlalt", "0.1.116",
            "Ctrl+Alt panel: Done, Pause and your tasks from anywhere",
            "Hold Ctrl+Alt (or press Ctrl+Alt+Space) and a panel rises from the overlay with Done, Pause, +10 min, this session's tasks, the sound and shortcuts.",
            IsRelevant: () => true,
            IsSetUp: () => overlay.Current.PanelSeen,
            Step: ViewModels.AssistantStep.PanelCtrlAlt),
        new SetupFeature(
            "overlay.hide", "0.1.120",
            "Ctrl+Alt+H: hide the overlay until you want it",
            "Press Ctrl+Alt+H in any app to hide the overlay (it stays hidden until you press it again, even after a restart; while it is hidden, other apps get AB's Ctrl+Alt shortcuts unless Settings › Overlay keeps them). The Ctrl+Alt panel also has a button that turns the overlay off, which Today or Settings turn back on.",
            IsRelevant: () => true,
            IsSetUp: () => overlay.Current.HideShortcutSeen,
            Step: ViewModels.AssistantStep.PanelCtrlAlt),
        new SetupFeature(
            "overlay.hiddenKeys", "0.1.148",
            "Hidden overlay, free shortcuts",
            "While Ctrl+Alt+H hides the overlay, AB now lets go of its other Ctrl+Alt shortcuts (Ctrl+Alt+N, Ctrl+Alt+Space, the Ctrl+Alt peek) so other apps get them; only Ctrl+Alt+H stays. To keep them while it is hidden, turn on Settings › Overlay › Keep shortcuts while the overlay is hidden.",
            IsRelevant: () => overlay.Current.HideShortcutSeen,
            IsSetUp: () => overlay.Current.KeepShortcutsWhileHidden,
            Step: ViewModels.AssistantStep.PanelCtrlAlt),
        new SetupFeature(
            "calendar.rules", "0.1.123",
            "Calendar events: let them shape your guarded windows",
            "Give a calendar event, or a whole calendar by keywords or for every event, a day plan category, so the guards follow the real day. A looser change waits first; Today shows what came from the calendar.",
            IsRelevant: () => true,
            IsSetUp: () => calendarOverlay.Classifications.Count > 0 || calendarOverlay.PendingClassifications.Count > 0
                || !calendarOverlay.Rules.Active.IsEmpty || calendarOverlay.Rules.Pending is not null,
            Step: ViewModels.AssistantStep.CalendarRules),
    };
}
