using System.Reflection;
using System.Text.Json;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.AppChecks.Shared;
using G = AccountabiliBuddy.Core.Goals;
using GS = AccountabiliBuddy.App.Services.Goals;
using static AccountabiliBuddy.Checks.Shared.CheckLog;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>Round 2 R5b1: goal menu, Edit / New goal, areas, Settings > Goals, Q375 (own temp database; the real goals store and rules).</summary>
internal static class GoalMenuAndEditorChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var store = w.Store;
        var wait = w.Wait;
        var b1Protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string b1Dir = DataDirGuard.NewFolder("r5b1");
        DateTime b1Local = new(2026, 11, 12, 10, 30, 0);
        var b1Clock = new Clock(new DateTimeOffset(b1Local, TimeZoneInfo.Local.GetUtcOffset(b1Local)));
        var b1Db = new LocalDatabase(b1Dir);
        var b1Docs = new SqliteJsonDocumentStore(b1Db, b1Clock);
        var b1Config = new ConfigurationService(new SqliteProfileStore(b1Db, b1Clock), b1Docs, b1Clock);
        var b1Engine = new SessionEngine(b1Clock);
        var b1Sessions = new SessionController(b1Engine, b1Config, b1Clock);
        var b1Daily = new GoalService(b1Docs);
        b1Daily.LoadBlocking();
        await b1Daily.SetAsync(120);
        var b1Store = new GS.GoalStore(b1Docs, b1Protector, b1Clock);
        GS.GoalsMigration.RunBlocking(b1Db, b1Store, b1Clock, b1Dir);
        bool b1Pb = false;
        TimeSpan b1Wait = TimeSpan.FromMinutes(10);
        var b1Goals = new GS.GoalsService(b1Store, b1Daily, b1Sessions, b1Clock, () => b1Pb, () => false, () => b1Wait);
        var b1Today = DateOnly.FromDateTime(b1Local);
        TimeZoneInfo b1Zone = TimeZoneInfo.Local;
        var b1Calendar = new Dictionary<Guid, IReadOnlyList<LocalWindow>>();
        var b1Data = new GS.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, b1Store, b1Clock)
        {
            CalendarWindows = () => b1Calendar,
        };
        await b1Data.ReloadAsync();
        Guid b1Category = b1Config.Current.DayPlan.Categories.First().Id;
        var b1Lookups = new AccountabiliBuddy.App.ViewModels.GoalEditorLookups(
            [new AccountabiliBuddy.App.ViewModels.GoalChoice(TaskLabel.IdFor("Spanish").ToString(), "Spanish")],
            [new AccountabiliBuddy.App.ViewModels.GoalChoice(b1Category.ToString(), "Work")],
            true,
            [new AccountabiliBuddy.App.ViewModels.GoalChoice("spanish", "spanish", Note: "+1 within 1 day · 3 safe days")],
            false);
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel NewEditor(G.Goal? goal = null, AccountabiliBuddy.App.ViewModels.GoalEditSection at = AccountabiliBuddy.App.ViewModels.GoalEditSection.Basics, bool focusActive = false) =>
            new(b1Goals, b1Data, b1Lookups, goal, at, b1Today, b1Zone, focusActive);
        G.Goal? B1Goal(Guid id) => b1Store.Lists.Goals.FirstOrDefault(goal => goal.Id == id && goal.IsLive);

        // New goal: steps, Create now after Target.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel newOne = NewEditor();
        bool closed1 = false;
        newOne.CloseRequested += (_, _) => closed1 = true;
        newOne.NextCommand.Execute(null);
        bool blockedOnName = newOne.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.Basics && newOne.Message == "Give the goal a name.";
        Check("r5b1/new: New goal has five steps (Basics › Target › Tracking & sources › Reminders › Notes), 'Step 1 of 5', no Create now on Basics, Next needs a name",
            newOne.IsNew && newOne.Nav.Select(item => item.Title).SequenceEqual(["Basics", "Target", "Tracking & sources", "Reminders", "Notes"])
            && newOne.StepText == "Step 1 of 5" && !newOne.CanCreateNow && blockedOnName && newOne.NextText == "Next: Target");
        newOne.Name = "Spanish";
        newOne.KindIndex = 2; // Time
        newOne.NextCommand.Execute(null);
        newOne.Target.Amount = 15;
        newOne.Target.TargetAmount = 50; // hours
        newOne.Target.TargetDate = b1Today.AddDays(80).ToDateTime(TimeOnly.MinValue);
        bool amberBox = newOne.Target.WhatItTakes is { IsAvailable: true, IsAmber: true };
        newOne.Target.TargetAmount = 10;
        bool greenBox = newOne.Target.WhatItTakes is { IsAvailable: true, IsGreen: true } && newOne.Target.WhatItTakes.Verdict == "Your 15 min a day already covers it";
        Check("r5b1/new: Target is step 2 ('Step 2 of 5', Basics ✓) with the live What it takes box: amber when 15 min a day can't reach the target, green when it covers it",
            newOne.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.Target && newOne.StepText == "Step 2 of 5" && newOne.Nav[0].IsDone && amberBox && greenBox);
        Check("r5b1/new: the Target footnote says raising and lowering this goal apply at once (it feeds no guard; only Deep work waits)",
            newOne.Target.Footnote.Contains("applies at once", StringComparison.Ordinal) && newOne.Target.Footnote.Contains("Only Deep work", StringComparison.Ordinal));
        Check("r5b1/new: 'Create now' is offered once Basics and Target are valid (brief §10 Q11)", newOne.CanCreateNow && !newOne.IsLastStep);
        bool createdNow = await newOne.CreateAsync();
        G.Goal? spanish = newOne.CreatedId is Guid spanishId ? B1Goal(spanishId) : null;
        Check("r5b1/new: Create now after Target makes the goal (time, 15 min a day, 10h by its date, ticked by hand to start with) and closes",
            createdNow && closed1 && spanish is { Name: "Spanish", Kind: G.GoalKind.Time, BuiltIn: false }
            && spanish.Target is { Period: G.GoalPeriod.Day, Amount: 15, TargetAmount: 600, Unit: G.GoalUnit.Minutes }
            && spanish.Target.TargetDate == b1Today.AddDays(80) && spanish.Sources.Count == 1 && spanish.Sources[0].Type == G.GoalSourceType.Hand
            && spanish.AreaId == GS.GoalDefaults.WorkAreaId);

        // New goal: every step, Create on the last.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel full = NewEditor();
        full.Name = "Run";
        full.KindIndex = 0; // Habit
        full.NextCommand.Execute(null);
        full.Target.PeriodIndex = 1; // Weekly
        full.Target.Amount = 3;
        full.NextCommand.Execute(null);
        bool onSources = full.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources && full.StepText == "Step 3 of 5";
        bool calendarAdded = full.Sources.Add(G.GoalSourceType.CalendarCategory);
        full.NextCommand.Execute(null);
        bool heldForCategory = full.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources && full.Message is string pick && pick.Contains("category", StringComparison.Ordinal);
        full.Sources.Rows.First(row => row.Type == G.GoalSourceType.CalendarCategory).SelectedCategory = b1Lookups.CalendarCategories[0];
        full.NextCommand.Execute(null);
        full.Reminders.AddReminderCommand.Execute(null);
        full.Reminders.Rows[0].TimeText = "7:30 pm";
        full.Reminders.Rows[0].Reason = "after work";
        bool reminderDefaults = full.Reminders.SkipWhenDone && full.Reminders.NudgeWhenBehind; // AccountabiliBuddy mode: nudge on by default
        full.NextCommand.Execute(null);
        full.Notes = "Why: https://example.com/plan, and more";
        bool lastStep = full.IsLastStep && !full.CanCreateNow && full.StepText == "Step 5 of 5" && full.NoteLinks.SequenceEqual(["https://example.com/plan"]);
        bool createdAtEnd = await full.CreateAsync();
        G.Goal? run = full.CreatedId is Guid runId ? B1Goal(runId) : null;
        G.GoalReminder? runReminder = run is null ? null : b1Store.Lists.Reminders.FirstOrDefault(item => item.GoalId == run.Id && item.IsLive);
        Check("r5b1/new: the last step (Notes, 'Step 5 of 5') offers Create (not Create now); a source missing its choice holds Next with why",
            onSources && calendarAdded && heldForCategory && lastStep);
        Check("r5b1/new: Create on the last step saves the target (3× a week), the sources (by hand + the calendar category), the reminder and the notes",
            createdAtEnd && run is { Kind: G.GoalKind.Habit, Target: { Period: G.GoalPeriod.Week, Amount: 3, Unit: G.GoalUnit.YesNo } }
            && run.Sources.Select(rule => rule.Type).SequenceEqual([G.GoalSourceType.Hand, G.GoalSourceType.CalendarCategory])
            && run.Sources[1].CalendarCategoryId == b1Category && run.Notes == "Why: https://example.com/plan, and more"
            && runReminder is { Days: G.GoalReminderDays.EveryDay, Repeat: true, Reason: "after work", SkipWhenDone: true, NudgeWhenBehind: true }
            && runReminder.Time == new TimeOnly(19, 30) && reminderDefaults);

        // Edit goal: sections, save; lowering a non-Deep-work goal applies at once, also during a session (§10 Q6).
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel editRun = NewEditor(run, AccountabiliBuddy.App.ViewModels.GoalEditSection.Target);
        Check("r5b1/edit: Edit goal has Basics, Target, Tracking & sources, Reminders, On screen, Notes and opens at the asked section",
            editRun.Nav.Select(item => item.Title).SequenceEqual(["Basics", "Target", "Tracking & sources", "Reminders", "On screen", "Notes"])
            && editRun.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.Target && editRun.Nav[1].IsCurrent && editRun.HeaderTitle == "Edit goal · Run");
        editRun.Target.Amount = 2;
        editRun.Name = "Run outside";
        bool editSaved = await editRun.SaveAsync();
        Check("r5b1/edit: Save applies a lower target and a new name at once (not Deep work: it feeds no guard)",
            editSaved && B1Goal(run!.Id) is { Name: "Run outside", Target.Amount: 2 });
        b1Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel inSession = NewEditor(B1Goal(run!.Id));
        inSession.Target.Amount = 1;
        bool sessionSaved = await inSession.SaveAsync();
        Check("r5b1/edit: during a session a non-Deep-work goal's lower target still applies at once", sessionSaved && B1Goal(run.Id)?.Target.Amount == 1);
        b1Engine.EndSession();

        // Active off = paused (not for Deep work).
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel pauseRun = NewEditor(B1Goal(run.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.Basics, focusActive: true);
        pauseRun.IsActive = false;
        await pauseRun.SaveAsync();
        bool pausedNow = B1Goal(run.Id)?.IsPausedOn(b1Today) == true;
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel resumeRun = NewEditor(B1Goal(run.Id));
        bool loadedOff = !resumeRun.IsActive;
        resumeRun.IsActive = true;
        await resumeRun.SaveAsync();
        Check("r5b1/active: Active off and Save pauses the goal from today (the menu's Pause goal… opens it with the switch focused); on again resumes",
            pauseRun.FocusActive && pausedNow && loadedOff && B1Goal(run.Id)?.IsPausedOn(b1Today) == false);
        G.Goal deepWork = b1Goals.DeepWork!;
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel editDeep = NewEditor(deepWork);
        editDeep.IsActive = false;
        editDeep.Name = "Deep work, focused";
        await editDeep.SaveAsync();
        Check("r5b1/active: Deep work can't be paused or deleted (switch and Delete off); its name still saves, it stays unpaused",
            !editDeep.CanPause && !editDeep.CanDelete && editDeep.IsDeepWork && B1Goal(G.Goal.DeepWorkId) is { Name: "Deep work, focused", Pauses: null });

        // Deep work's targets in Edit goal go through its waiting rule.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel deepTarget = NewEditor(b1Goals.DeepWork, AccountabiliBuddy.App.ViewModels.GoalEditSection.Target);
        deepTarget.Target.DailyMinutes = 60;
        await deepTarget.SaveAsync();
        Check("r5b1/edit: lowering Deep work's daily target in Edit goal waits (the goal document keeps 120) and the dialog says when",
            b1Daily.Current.DailyMinutes == 120 && b1Goals.DeepWorkSettings.PendingDaily is { Amount: 60 } && deepTarget.Message is string waitNote
            && waitNote.Contains("lowers to 1h", StringComparison.Ordinal));
        await b1Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Daily);

        // Delete (not Deep work); Track time only waits.
        AccountabiliBuddy.App.ViewModels.GoalConfirmRequest deleteDeep = AccountabiliBuddy.App.ViewModels.GoalConfirmPrompts.DeleteGoal(b1Goals, G.Goal.DeepWorkId);
        AccountabiliBuddy.App.ViewModels.GoalConfirmRequest trackOnly = AccountabiliBuddy.App.ViewModels.GoalConfirmPrompts.TrackTimeOnly(b1Goals);
        string? trackNote = await trackOnly.Run();
        Check("r5b1/delete: Deep work can't be deleted; Track time only (AccountabiliBuddy mode, no session) waits and says until when",
            !deleteDeep.CanRun && trackOnly.CanRun && trackNote is string tracked && tracked.StartsWith("Track time only waits until", StringComparison.Ordinal)
            && !b1Goals.DeepWorkSettings.TrackTimeOnly && b1Goals.DeepWorkSettings.PendingTrackTimeOnly is not null);
        await b1Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.TrackTimeOnly);
        b1Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        AccountabiliBuddy.App.ViewModels.GoalConfirmRequest trackInSession = AccountabiliBuddy.App.ViewModels.GoalConfirmPrompts.TrackTimeOnly(b1Goals);
        Check("r5b1/delete: during a session Track time only can't start (the question offers Close only)",
            !trackInSession.CanRun && trackInSession.Text.StartsWith("Not during a session", StringComparison.Ordinal));
        b1Engine.EndSession();

        // The goal menu (no shortcut letters; the boards' order).
        var b1Page = new AccountabiliBuddy.App.ViewModels.GoalsViewModel(b1Goals, b1Data, () => b1Pb)
        {
            SessionPresets = () => [new AccountabiliBuddy.App.ViewModels.GoalSessionPreset(Guid.NewGuid(), "Writing", false), new AccountabiliBuddy.App.ViewModels.GoalSessionPreset(Guid.NewGuid(), "QS - Default", true)],
            SessionRunning = () => b1Sessions.State.IsActive,
            OpenStartControls = () => { },
        };
        b1Page.SetShown(true);
        AccountabiliBuddy.App.ViewModels.GoalEditRequest? asked = null;
        b1Page.EditGoalRequested += (_, request) => asked = request;
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> spanishMenu = b1Page.GoalMenu(spanish!.Id);
        string[] spanishOrder = spanishMenu.Where(entry => !entry.IsSeparator).Select(entry => entry.Header).ToArray();
        Check("r5b1/menu: the goal menu reads: name; Start a session ›; Add time by hand…; Edit goal…, Reminders…, Move to area ›, Show on Today, Pause goal…; Delete goal… (red, last)",
            spanishOrder.SequenceEqual(["Spanish", "Start a session", "Add time by hand…", "Edit goal…", "Reminders…", "Move to area", "Show on Today", "Pause goal…", "Delete goal…"])
            && spanishMenu[^1].IsDanger && spanishMenu.All(entry => entry.Shortcut is null), string.Join(" | ", spanishOrder));
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> presets = spanishMenu.First(entry => entry.Header == "Start a session").Children!;
        Check("r5b1/menu: Start a session › lists the presets inline (the default first, ✓), then Custom…",
            presets.Where(entry => !entry.IsSeparator && !entry.IsHeading).Select(entry => entry.Header).SequenceEqual(["QS - Default", "Writing", "Custom…"])
            && presets.First(entry => entry.Header == "QS - Default").IsChecked && !presets.First(entry => entry.Header == "Writing").IsChecked);
        spanishMenu.First(entry => entry.Header == "Pause goal…").Command!.Execute(null);
        Check("r5b1/menu: Pause goal… opens Edit goal with the Active switch (the only place that pauses)",
            asked is { Section: AccountabiliBuddy.App.ViewModels.GoalEditSection.Basics, FocusActive: true } && asked.GoalId == spanish.Id && B1Goal(spanish.Id)?.IsPausedOn(b1Today) == false);
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> deepMenu = b1Page.GoalMenu(G.Goal.DeepWorkId);
        Check("r5b1/menu: Deep work's menu ends with 'Track time only, no target' (no Delete); its Pause goal and hand time are greyed",
            deepMenu[^1].Header == "Track time only, no target" && !deepMenu.Any(entry => entry.Header.StartsWith("Delete", StringComparison.Ordinal))
            && deepMenu.First(entry => entry.Header == "Pause goal").Command is null && deepMenu.First(entry => entry.Header == "Add time by hand…").Command is null);
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> runMenu = b1Page.GoalMenu(run.Id);
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry tick = runMenu.First(entry => entry.Header == "Tick today");
        if (tick.Command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand tickAsync)
        {
            await tickAsync.ExecuteAsync(null);
        }

        b1Data.Recompute();
        bool ticked = G.GoalCounting.Day(B1Goal(run.Id)!, b1Data.Current, b1Today, b1Today).Hit;
        Check("r5b1/menu: a habit's quick log is Tick today (a hand entry for today); its menu then offers Untick today",
            ticked && b1Page.GoalMenu(run.Id).Any(entry => entry.Header == "Untick today"));
        G.Goal milestone = new(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Ship it", "flag", "#264653", G.GoalKind.Milestone,
            new G.GoalTarget(G.GoalPeriod.Week, null, G.GoalUnit.Count), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)], b1Clock.Now, 9, b1Clock.Now);
        await b1Goals.AddGoalAsync(milestone);
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry openTasks = b1Page.GoalMenu(milestone.Id).First(entry => entry.Header == "Open its tasks");
        Check("r5b1/menu: a milestone's 'Open its tasks' is live since GS5a (no longer 'Coming soon') and says none are linked yet", openTasks.Command is not null && openTasks.Note == "None linked yet");
        // GS5a: the goal page lists its linked tasks, "Open its tasks" shows the goal and asks for the Tasks card.
        var gs5aOpenedTasks = 0;
        b1Page.TasksCardRequested += (_, _) => gs5aOpenedTasks++;
        b1Data.TaskLinks = () =>
        [
            new G.GoalTaskLink(Guid.NewGuid(), milestone.Id, "Write the docs", null),
            new G.GoalTaskLink(Guid.NewGuid(), milestone.Id, "Ship the build", b1Clock.Now.AddHours(-1)),
            new G.GoalTaskLink(Guid.NewGuid(), spanish.Id, "Other goal's task", null),
        ];
        b1Data.Recompute();
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry gs5aOpen = b1Page.GoalMenu(milestone.Id).First(entry => entry.Header == "Open its tasks");
        gs5aOpen.Command!.Execute(null);
        Check("gs5a/menu: 'Open its tasks' says 2 linked, shows the milestone's page and asks for the Tasks card once",
            gs5aOpen.Note == "2 linked" && b1Page.SelectedId == milestone.Id && gs5aOpenedTasks == 1, $"{gs5aOpen.Note} {gs5aOpenedTasks}");
        Check("gs5a/page: the Tasks card shows (a milestone with the source or a task linked) with the open task first, then the finished one",
            b1Page.Detail.HasTasksCard && b1Page.Detail.LinkedTasks.Select(row => row.Title + (row.IsDone ? " ✓" : "")).SequenceEqual(["Write the docs", "Ship the build ✓"])
            && b1Page.Detail.TasksFoot == "1 of 2 finished", $"{b1Page.Detail.TasksFoot} {string.Join("|", b1Page.Detail.LinkedTasks.Select(row => row.Title))}");
        b1Page.Select(spanish.Id);
        Check("gs5a/page: another goal's page lists only its own tasks, and no card when it has none and no task source",
            b1Page.Detail.LinkedTasks.Select(row => row.Title).SequenceEqual(["Other goal's task"]) && b1Page.Detail.HasTasksCard);
        b1Data.TaskLinks = null;
        b1Data.Recompute();
        b1Page.Select(milestone.Id);
        Check("gs5a/page: with no links and no task source the card is gone", !b1Page.Detail.HasTasksCard && b1Page.Detail.LinkedTasks.Count == 0 && b1Page.Detail.TasksFoot.Contains("Link to goal", StringComparison.Ordinal));
        // the sources the editor offers
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel gs5aEditor = NewEditor(B1Goal(milestone.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources);
        Check("gs5a/sources: both task sources are real tiles now, each can be added once, and their rows say what they count",
            gs5aEditor.Sources.Tiles.Any(tile => tile.Key == "goalField" && !tile.IsComingSoon) && gs5aEditor.Sources.Tiles.Any(tile => tile.Key == "milestoneTasks" && !tile.IsComingSoon)
            && gs5aEditor.Sources.Add(G.GoalSourceType.MilestoneTasks) && !gs5aEditor.Sources.Add(G.GoalSourceType.MilestoneTasks)
            && gs5aEditor.Sources.Add(G.GoalSourceType.GoalField) && !gs5aEditor.Sources.Add(G.GoalSourceType.GoalField)
            && gs5aEditor.Sources.Rows.Last().Title == "A task carries this goal" && gs5aEditor.Sources.Rows.Any(row => row.Title == "Milestone tasks" && row.Detail.Contains("finish", StringComparison.Ordinal))
            && gs5aEditor.Sources.Problem is null);
        // GS5 review S3: milestone tasks only count on a milestone, so the tile is greyed with its reason on any other kind until the kind changes.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel gs5aHabit = NewEditor(B1Goal(spanish.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources);
        AccountabiliBuddy.App.ViewModels.GoalSourceTileViewModel gs5aTile = gs5aHabit.Sources.Tiles.First(tile => tile.Key == "milestoneTasks");
        bool greyedOnHabit = !gs5aTile.CanAdd && gs5aTile.Unavailable is not null && gs5aTile.ButtonText == "Milestones only" && !gs5aHabit.Sources.Add(G.GoalSourceType.MilestoneTasks);
        gs5aHabit.KindIndex = gs5aHabit.KindChoices.ToList().FindIndex(text => text.StartsWith("Milestone", StringComparison.Ordinal));
        Check("gs5a/sources: milestone tasks are greyed with a reason on a habit and open up when the kind becomes a milestone",
            greyedOnHabit && gs5aTile.CanAdd && gs5aTile.Unavailable is null && gs5aHabit.Sources.Add(G.GoalSourceType.MilestoneTasks), $"{greyedOnHabit} {gs5aTile.CanAdd}");

        b1Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry startWhileRunning = b1Page.GoalMenu(spanish.Id).First(entry => entry.Header == "Start a session");
        b1Engine.EndSession();
        Check("r5b1/menu: while a session runs, Start a session is greyed (never a second start around the session rules)",
            startWhileRunning.Command is null && startWhileRunning.Children is null && startWhileRunning.Note == "A session is running");

        // Move to area, Edit area, the area delete flow, Options › Areas order.
        var fitnessEditor = new AccountabiliBuddy.App.ViewModels.GoalAreaEditorViewModel(b1Goals, null) { Name = "Fitness" };
        bool areaSaved = await fitnessEditor.SaveAsync();
        Guid fitness = fitnessEditor.SavedId ?? Guid.Empty;
        await b1Page.MoveToAreaAsync(spanish.Id, fitness);
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry moveEntry = b1Page.GoalMenu(spanish.Id).First(entry => entry.Header == "Move to area");
        Check("r5b1/area: a new area saves; Move to area › moves the goal at once and ticks its area",
            areaSaved && B1Goal(spanish.Id)?.AreaId == fitness && moveEntry.Value == "Fitness"
            && moveEntry.Children!.First(entry => entry.Header == "Fitness").IsChecked && !moveEntry.Children!.First(entry => entry.Header == "Work").IsChecked);
        Check("r5b1/area: the store refuses deleting an area that still holds a goal", await b1Goals.DeleteAreaAsync(fitness) == GS.GoalChangeResult.NotAllowed);
        var deleteFitness = new AccountabiliBuddy.App.ViewModels.GoalAreaEditorViewModel(b1Goals, b1Store.Lists.Areas.First(area => area.Id == fitness));
        bool firstPress = await deleteFitness.DeleteAsync();
        bool asks = !firstPress && deleteFitness.IsConfirmingDelete && deleteFitness.DeleteText.StartsWith("Its goal moves to Work", StringComparison.Ordinal)
            && b1Store.Lists.Areas.Any(area => area.Id == fitness && area.IsLive);
        bool secondPress = await deleteFitness.DeleteAsync();
        Check("r5b1/area: Delete asks first and says where its goals go; then the goals move (to Work) and the area goes",
            asks && secondPress && B1Goal(spanish.Id)?.AreaId == GS.GoalDefaults.WorkAreaId && !b1Store.Lists.Areas.Any(area => area.Id == fitness && area.IsLive));
        var learning = new AccountabiliBuddy.App.ViewModels.GoalAreaEditorViewModel(b1Goals, null) { Name = "Learning" };
        await learning.SaveAsync();
        var areasList = new AccountabiliBuddy.App.ViewModels.GoalAreasViewModel(b1Goals);
        await areasList.Rows.Last().MoveUpCommand.ExecuteAsync(null);
        Check("r5b1/area: Options › Areas lists every area with its count; ↑ puts Learning before Work (positions saved)",
            areasList.Rows.Select(row => row.Name).SequenceEqual(["Learning", "Work"]) && areasList.Rows[1].CountText.EndsWith("goals", StringComparison.Ordinal)
            && b1Store.Lists.Areas.Where(area => area.IsLive).OrderBy(area => area.Position).First().Name == "Learning");
        areasList.Dispose();

        // Tracking & sources: Coming soon tiles inert; Beeminder reads its cached list; Deep work locked.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel sources = NewEditor(B1Goal(spanish.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources);
        int rowsBefore = sources.Sources.Rows.Count;
        foreach (AccountabiliBuddy.App.ViewModels.GoalSourceTileViewModel soon in sources.Sources.SoonTiles)
        {
            soon.AddCommand.Execute(null);
        }

        Check("r5b1/sources: the Coming soon tiles (Garmin, Focusmate, Toggl, RescueTime, GitHub, Strava, Webhook, CSV; GS5a took the task goal link and milestone tasks out) are greyed, say 'Not available yet' and add nothing",
            sources.Sources.SoonTiles.Select(tile => tile.Key).SequenceEqual(["garmin", "focusmate", "toggl", "rescueTime", "github", "strava", "webhook", "csv"])
            && sources.Sources.SoonTiles.All(tile => tile.IsComingSoon && !tile.AddCommand.CanExecute(null) && tile.Tooltip == "Not available yet")
            && sources.Sources.Rows.Count == rowsBefore && !sources.Sources.Add(G.GoalSourceType.HealthWeight));
        sources.Sources.Tiles.First(tile => tile.Key == "beeminder").AddCommand.Execute(null);
        AccountabiliBuddy.App.ViewModels.GoalSourceRowViewModel bee = sources.Sources.Rows.Last();
        bee.SelectedBeeminder = bee.BeeminderGoals[0];
        bool phoneNote = sources.Sources.Tiles.Where(tile => tile.Key is "healthConnect" or "pixelWatch").All(tile => tile.Note == "Measured on your phone") && sources.Sources.Tiles.First(tile => tile.Key == "screenTime").Note != "Measured on your phone"; // ST2: screen time is measured on this PC too
        await sources.SaveAsync();
        G.GoalSourceRule? beeRule = B1Goal(spanish.Id)?.Sources.FirstOrDefault(rule => rule.Type == G.GoalSourceType.Beeminder);
        Check("r5b1/sources: Beeminder (connected) links a goal from the cached list, Read only; phone sources say 'Measured on your phone'; the rule line is there",
            beeRule is { BeeminderSlug: "spanish", BeeminderDirection: G.GoalBeeminderDirection.Read } && phoneNote
            && sources.Sources.RuleLine == "Sources add up · overlapping time counts once · your edits win"
            && b1Page.GoalMenu(spanish.Id).Any(entry => entry.Header == "Open in Beeminder"));
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel deepSources = NewEditor(b1Goals.DeepWork, AccountabiliBuddy.App.ViewModels.GoalEditSection.TrackingAndSources);
        Check("r5b1/sources: Deep work's sources are locked to all counted focus (no tile can add, the one row has no switch or remove) and it says why",
            deepSources.Sources.IsDeepWork && deepSources.Sources.Rows.Count == 1 && deepSources.Sources.Rows[0] is { Type: G.GoalSourceType.FocusAll, IsLocked: true, ShowsSwitch: false }
            && deepSources.Sources.Tiles.All(tile => !tile.AddCommand.CanExecute(null)) && !deepSources.Sources.Add(G.GoalSourceType.Hand)
            && deepSources.Sources.LockedReason.Contains("guards", StringComparison.Ordinal));

        // Calendar source: counts for its goal, never for the guards' focus total.
        DateTime meetingStart = b1Today.ToDateTime(new TimeOnly(9, 0));
        var events = new List<CalendarEvent>
        {
            new("m1", "cal", "Standup", meetingStart, meetingStart.AddMinutes(30), false),
            new("m2", "cal", "Planning", meetingStart.AddMinutes(15), meetingStart.AddMinutes(60), false),
            new("m3", "cal", "Off-site", b1Today.ToDateTime(TimeOnly.MinValue), b1Today.AddDays(1).ToDateTime(TimeOnly.MinValue), true),
        };
        var classifications = events.Select(item => new EventClassification("cal", item.ClassificationKey, ClassificationScope.ThisEvent, b1Category)).ToList();
        IReadOnlyDictionary<Guid, IReadOnlyList<LocalWindow>> windows = GS.GoalCalendarWindows.From(events, b1Config.Current.DayPlan, classifications, CalendarRuleSet.Empty);
        foreach ((Guid key, IReadOnlyList<LocalWindow> value) in windows)
        {
            b1Calendar[key] = value;
        }

        b1Data.Recompute();
        var b1DeepWorkService = new DeepWorkService(b1Sessions, b1Daily, () => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => false);
        b1DeepWorkService.CheckNow();
        var meetingsGoal = new G.Goal(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Meetings", "work", "#457B9D", G.GoalKind.Time,
            new G.GoalTarget(G.GoalPeriod.Day, 30, G.GoalUnit.Minutes), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.CalendarCategory, CalendarCategoryId: b1Category)],
            b1Clock.Now.AddDays(-1), 10, b1Clock.Now);
        Check("r5b1/calendar: classified events become one merged window per category (all-day left out); the calendar goal counts 60 min",
            windows.TryGetValue(b1Category, out IReadOnlyList<LocalWindow>? merged) && merged.Count == 1 && merged[0].End - merged[0].Start == TimeSpan.FromMinutes(60)
            && Math.Abs(G.GoalCounting.Day(meetingsGoal, b1Data.Current, b1Today, b1Today).Minutes - 60) < 0.01);
        Check("r5b1/calendar: calendar minutes never reach the guards' focus total or Deep work (plan §3b 7)",
            b1DeepWorkService.FocusedOn(b1Today) == TimeSpan.Zero && b1DeepWorkService.Progress.Focused == TimeSpan.Zero
            && G.GoalCounting.Day(b1Goals.DeepWork!, b1Data.Current, b1Today, b1Today).Minutes == 0);

        // Q375: the older daily-goal screens through GoalsService's one rule (the stricter one).
        var card = new AccountabiliBuddy.App.ViewModels.GoalCardViewModel(b1DeepWorkService, b1Daily)
        {
            LowerWaits = () => false,
        };
        card.SetDailyGoal = async minutes => b1Goals.DailyGoalNote(await b1Goals.SetDailyGoalAsync(minutes));
        card.EditCommand.Execute(null);
        card.GoalMinutes = 60;
        await card.SaveCommand.ExecuteAsync(null);
        bool cardWaits = b1Daily.Current.DailyMinutes == 120 && b1Goals.DeepWorkSettings.PendingDaily is { Amount: 60 } && card.Message is string cardNote
            && cardNote.Contains("waits until", StringComparison.Ordinal);
        await b1Goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Daily);
        b1Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        card.EditCommand.Execute(null);
        card.GoalMinutes = 60;
        await card.SaveCommand.ExecuteAsync(null);
        bool cardRefused = b1Daily.Current.DailyMinutes == 120 && b1Goals.DeepWorkSettings.PendingDaily is null && card.Message is string refusedNote
            && refusedNote.Contains("during a session", StringComparison.Ordinal);
        card.EditCommand.Execute(null);
        card.GoalMinutes = 150;
        await card.SaveCommand.ExecuteAsync(null);
        bool cardRaises = b1Daily.Current.DailyMinutes == 150 && card.Message is null;
        b1Engine.EndSession();
        Check("r5b1/q375: the goal card can't lower the daily goal at once outside PB: it waits (with when), and during a session it's refused; raising applies at once",
            cardWaits && cardRefused && cardRaises);
        b1Pb = true;
        b1Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        GS.GoalChangeResult pbLower = await b1Goals.SetDailyGoalAsync(90);
        b1Engine.EndSession();
        b1Pb = false;
        Check("r5b1/q375: in ProductaBuddy mode the same rule lowers at once, also during a session (Q362)", pbLower == GS.GoalChangeResult.Applied && b1Daily.Current.DailyMinutes == 90);
        var notReadyStore = new GS.GoalStore(b1Docs, b1Protector, b1Clock);
        var notReady = new GS.GoalsService(notReadyStore, b1Daily, b1Sessions, b1Clock, () => false, () => false, () => b1Wait);
        GS.GoalChangeResult lowerWithoutGoals = await notReady.SetDailyGoalAsync(60);
        GS.GoalChangeResult raiseWithoutGoals = await notReady.SetDailyGoalAsync(100);
        Check("r5b1/q375: with this PC's goals not ready, a lowering is refused (it can't wait) and a raise still applies",
            lowerWithoutGoals == GS.GoalChangeResult.NotAvailable && raiseWithoutGoals == GS.GoalChangeResult.Applied && b1Daily.Current.DailyMinutes == 100);
        string appRoot = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "Documents", "Developer", "repos", "AccountabiliBuddy-tasks-ui", "src", "AccountabiliBuddy.App");
        appRoot = Directory.Exists(appRoot) ? appRoot : @"C:\Users\fblz\Documents\Developer\repos\AccountabiliBuddy-tasks-ui\src\AccountabiliBuddy.App";
        string ReadApp(string relative) => File.ReadAllText(Path.Combine(appRoot, relative));
        string appSource = ReadApp("App.axaml.cs");
        bool everyScreenRouted = new[] { "ViewModels/GoalCardViewModel.cs", "Services/StartOfDayAssistant.cs", "ViewModels/DpAssistantViewModel.cs", "ViewModels/SetupAssistantViewModel.cs" }
            .All(file => ReadApp(file).Contains("SetDailyGoal is { } setDaily", StringComparison.Ordinal));
        bool everyScreenWired = appSource.Contains("sessionViewModel.Goal.SetDailyGoal = ", StringComparison.Ordinal)
            && appSource.Contains("startOfDay.SetDailyGoal = ", StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.Matches(appSource, @"SetDailyGoal = minutes => SetDailyGoalAsync\(goal, minutes\)").Count >= 4;
        Check("r5b1/q375: the goal card, start-of-day card, day plan assistant and setup assistant each go through SetDailyGoal, and the app wires all four to GoalsService",
            everyScreenRouted && everyScreenWired);

        // Settings › Goals: the weekly review, tidy-up after it (moves the tidy-up), per-mode reminder defaults.
        var goalsSettings = new AccountabiliBuddy.App.ViewModels.GoalsSettingsViewModel(b1Goals);
        goalsSettings.ReviewDayIndex = (int)DayOfWeek.Thursday + 1;
        goalsSettings.ReviewTimeText = "7:15 PM";
        goalsSettings.SnoozeIndex = 1;
        goalsSettings.TidyUpAfter = true;
        goalsSettings.NudgeProductaBuddy = true;
        await goalsSettings.SaveAsync();
        await Task.Delay(300); // the switches above saved as they changed; let the queued writes land before the restart below
        GS.GoalPageSettings saved = b1Store.PageSettings;
        Check("r5b1/settings: Settings › Goals saves the review day, time, snooze length, tidy-up after and the per-mode nudge defaults (goals.settings)",
            saved.ReviewSettings is { Day: DayOfWeek.Thursday, SnoozeDays: 2, TidyUpAfter: true } && saved.ReviewSettings.Time == new TimeOnly(19, 15)
            && saved.ReminderDefaults is { SkipWhenDone: true, NudgeWhenBehindAccountabiliBuddy: true, NudgeWhenBehindProductaBuddy: true }
            && goalsSettings.ReviewSummary == "Thursdays at 7:15 PM, then the tidy-up");
        var reloadedStore = new GS.GoalStore(b1Docs, b1Protector, b1Clock);
        GS.GoalsMigration.RunBlocking(b1Db, reloadedStore, b1Clock, b1Dir);
        Check("r5b1/settings: the review settings survive a restart", reloadedStore.PageSettings.ReviewSettings == saved.ReviewSettings);
        b1Page.Refresh();
        Check("r5b1/settings: This week's review row follows the setting ('Thursdays · about 4 min, then the tidy-up')",
            b1Page.List.ThisWeek.ReviewNote == "Thursdays · about 4 min, then the tidy-up");

        var tidyTasks = new TaskStore(b1Docs, b1Protector, b1Clock) { SelfId = () => Guid.Parse("cccccccc-0000-0000-0000-000000000001") };
        tidyTasks.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, b1Clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var tidySettings = new TaskSettingsService(b1Docs, b1Clock, b1Sessions, () => b1Wait);
        tidySettings.LoadBlocking();
        var tidySessionTasks = new SessionTasksService(b1Docs, b1Protector, b1Sessions, b1Clock);
        tidySessionTasks.LoadBlocking();
        tidySessionTasks.Settings = tidySettings;
        tidySessionTasks.UseTaskStore(tidyTasks);
        var tidyActions = new TaskActionsService(tidyTasks, tidySessionTasks, b1Clock);
        DateTimeOffset realNow = b1Clock.Now;
        b1Clock.Now = realNow.AddDays(-60);
        await tidyActions.AddAsync(Guid.NewGuid(), "an old task", TaskBin.Later, null, null, null);
        await Task.Delay(150);
        b1Clock.Now = realNow;
        var tidyUp = new TaskTidyUpService(tidyTasks, tidyActions, tidySettings, b1Sessions, b1Docs, b1Clock);
        tidyUp.LoadBlocking();
        tidyUp.FollowsReviewOn = () => b1Store.PageSettings is { ReviewSettings.TidyUpAfter: true } goalSettings ? goalSettings.ReviewDay : null;
        string tidyDebug = $"follows={tidyUp.FollowsReview} card={(tidyUp.Card() is null ? "none" : "shown")} day={tidyUp.TidyUpDay} due={tidyUp.IsDueAfterReview()} untouched={AccountabiliBuddy.Core.Tasks.TaskUntouched.Of(tidyTasks.Lists, 3, b1Clock.GetUtcNow()).Count} tasks={tidyTasks.Lists.Tasks.Count} touched={string.Join(",", tidyTasks.Lists.Tasks.Select(t => t.Task.TouchedAt))} settingsReview={b1Store.PageSettings.ReviewSettings}";
        bool followsOn = tidyUp.FollowsReview && tidyUp.Card() is null && tidyUp.TidyUpDay == DayOfWeek.Thursday && tidyUp.IsDueAfterReview();
        goalsSettings.TidyUpAfter = false;
        await goalsSettings.SaveAsync();
        bool followsOff = !tidyUp.FollowsReview && tidyUp.Card() is not null && tidyUp.TidyUpDay == tidySettings.Current.TidyUpDay && !tidyUp.IsDueAfterReview();
        Check("r5b1/settings: 'Run the tidy-up straight after' moves the tidy-up to the review's day and hides its own card; off, the card and its day come back",
            followsOn && followsOff, $"{followsOn} {followsOff} {tidyDebug}");

        // Reminders section: saved through the store; PB defaults.
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel remind = NewEditor(B1Goal(spanish.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.Reminders);
        remind.Reminders.AddReminderCommand.Execute(null);
        remind.Reminders.Rows[0].DayIndex = 0; // Today
        remind.Reminders.Rows[0].TimeText = "9:30 PM";
        remind.Reminders.Rows[0].Reason = "last call";
        await remind.SaveAsync();
        G.GoalReminder? once = b1Store.Lists.Reminders.FirstOrDefault(item => item.GoalId == spanish.Id && item.IsLive);
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel removeIt = NewEditor(B1Goal(spanish.Id), AccountabiliBuddy.App.ViewModels.GoalEditSection.Reminders);
        bool listed = removeIt.Reminders.Rows.Count == 1 && removeIt.Reminders.Rows[0] is { DayPill: "Today", TimePill: "9:30 PM", RepeatText: "Once", Reason: "last call" };
        removeIt.Reminders.Rows[0].RemoveCommand.Execute(null);
        await removeIt.SaveAsync();
        Check("r5b1/reminders: a reminder added in Edit goal › Reminders is saved (Today, 9:30 PM, once, its reason) and listed with its pills; × removes it",
            once is { Days: G.GoalReminderDays.Today, Repeat: false, Reason: "last call" } && once.Time == new TimeOnly(21, 30) && once.Date == b1Today
            && listed && !b1Store.Lists.Reminders.Any(item => item.GoalId == spanish.Id && item.IsLive));
        goalsSettings.NudgeProductaBuddy = false;
        await goalsSettings.SaveAsync();
        b1Pb = true;
        var pbLookups = b1Lookups with { IsProductaBuddy = true };
        var pbNew = new AccountabiliBuddy.App.ViewModels.GoalEditorViewModel(b1Goals, b1Data, pbLookups, null, AccountabiliBuddy.App.ViewModels.GoalEditSection.Basics, b1Today, b1Zone);
        bool pbDefault = !pbNew.Reminders.NudgeWhenBehind && pbNew.Reminders.IsProductaBuddy && reminderDefaults;
        b1Pb = false;
        Check("r5b1/reminders: a new goal's rules start from Settings › Goals' per-mode defaults (nudge on in AccountabiliBuddy mode, off in PB; PB shows the badge)", pbDefault);

        // Stats: one goal's history, paused stretches hatched.
        G.Goal pausedGoal = new(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Read", "menu_book", "#6D597A", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Day, null, G.GoalUnit.YesNo), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)],
            new DateTimeOffset(new DateTime(2026, 6, 1, 9, 0, 0), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 6, 1))), 11, b1Clock.Now);
        await b1Goals.AddGoalAsync(pausedGoal);
        await b1Store.ChangeAsync(null, (lists, now) => lists with
        {
            Goals = lists.Goals.Select(goal => goal.Id == pausedGoal.Id ? goal with { Pauses = [new G.GoalPauseStretch(new DateOnly(2026, 9, 14), new DateOnly(2026, 10, 31))] } : goal).ToList(),
        });
        b1Page.Refresh();
        GS.GoalFacts readFacts = b1Page.Facts.First(facts => facts.Goal.Id == pausedGoal.Id);
        var history = new AccountabiliBuddy.App.ViewModels.StatsGoalHistoryViewModel(readFacts, b1Data.Current, b1Store.PageSettings, "Work");
        history.Heatmap.SetAvailableWidth(1200);
        bool hatched = history.Heatmap.Cells.Where(cell => cell.Date is DateOnly day && day >= new DateOnly(2026, 9, 14) && day <= new DateOnly(2026, 10, 30))
            .All(cell => cell.Mark == AccountabiliBuddy.App.Controls.HeatCellMark.Paused);
        Check("r5b1/stats: Stats for a goal lists 'Paused Sep 14 – Oct 30' and its year draws those days hatched (neither hit nor missed)",
            history.PausedStretches.SequenceEqual(["Paused Sep 14 – Oct 30"]) && hatched && history.Heatmap.Range == G.GoalHeatmapRange.Year
            && history.Heatmap.Cells.Any(cell => cell.Date == new DateOnly(2026, 9, 20)), string.Join(", ", history.PausedStretches));

        // Private text never in a log.
        Check("r5b1/private: goal names, notes and reasons aren't in any log file of the data folder",
            Directory.GetFiles(b1Dir, "*.log", SearchOption.AllDirectories).All(file =>
            {
                string text = File.ReadAllText(file);
                return !text.Contains("Spanish", StringComparison.Ordinal) && !text.Contains("after work", StringComparison.Ordinal) && !text.Contains("example.com", StringComparison.Ordinal);
            }));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(b1Dir, true); } catch (IOException) { }
    }
}
