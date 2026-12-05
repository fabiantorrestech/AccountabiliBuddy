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

namespace AccountabiliBuddy.AppChecks.Tasks;

/// <summary>M5 task 4 to M7 task 1: "End and mark the rest unfinished" and "Add anyway", conflict fixes, the unreadable task list, the reminder cards' actions, the toasts' kinds, Settings > Tasks.</summary>
internal static class TaskSessionEndAndSettingsChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var store = w.Store;
        var sessions = w.Sessions;
        var wait = w.Wait;
        var service = w.Service;
        Guid T(int n) => Guid.Parse($"bbbbbbbb-0000-0000-0000-{n:D12}");
        async Task Settle() => await Task.Delay(150);
        var taskStore = new TaskStore(store, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => T(1) };
        taskStore.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var sessionTasks = new SessionTasksService(store, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), sessions, clock);
        sessionTasks.LoadBlocking();
        sessionTasks.Settings = service;
        var settled = new PastSettledStore(store, clock);
        settled.LoadBlocking();
        sessionTasks.PastSettled = settled;
        sessionTasks.UseTaskStore(taskStore);
        var actions = new TaskActionsService(taskStore, sessionTasks, clock);
        TaskItem? Live(Guid id) => taskStore.Lists.Tasks.FirstOrDefault(item => item.Id == id && item.Task.IsLive)?.Task;

        for (int n = 11; n <= 14; n++)
        {
            await actions.AddAsync(T(n), "task " + n, TaskBin.Queued, null, null, null);
        }

        await Settle();
        TaskMoveOutcome three = await actions.MoveToSessionAsync([T(11), T(12), T(13)]);
        await Settle();
        Check("m5t4: three fit This session (cap 3)", three.Moved == 3 && sessionTasks.ActionsUsed == 3, $"{three.Moved} {sessionTasks.ActionsUsed}");
        TaskMoveOutcome full = await actions.MoveToSessionAsync([T(14)]);
        Check("m5t4: a 4th finds no room (the swap dialog's case)", full.Moved == 0 && full.NeedsRoom.SequenceEqual([T(14)]));
        TaskMoveOutcome shortReason = await actions.MoveToSessionAsync([T(14)], "short");
        Check("m5t4: Add anyway with a too-short reason adds nothing", shortReason.Moved == 0 && Live(T(14))?.Bin == TaskBin.Queued);
        TaskMoveOutcome anyway = await actions.MoveToSessionAsync([T(14)], "the client asked for it today");
        await Settle();
        Check("m5t4: Add anyway in the draft moves it in (recorded over the limit)", anyway.Moved == 1 && Live(T(14))?.Bin == TaskBin.Session);

        Check("m5t4: a session starts with This session's four", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Settle();
        DateTimeOffset start = sessionTasks.Current.SessionStart ?? default;
        Check("m5t4: the draft's over-limit add counts for the session (allowance 4)",
            sessionTasks.Current.Tasks.Count == 4 && sessionTasks.OverLimitCount(start) == 1 && sessionTasks.ActionAllowance == 4,
            $"{sessionTasks.Current.Tasks.Count} {sessionTasks.OverLimitCount(start)} {sessionTasks.ActionAllowance}");
        Check("m5t4: the outcome is offered during a real session with the task list", sessionTasks.CanEndToQueued);
        await sessionTasks.ToggleAsync(T(11));
        await sessionTasks.MarkRestUnfinishedAtEndAsync();
        Check("m5t4: the running checklist keeps the outcome until the end", sessionTasks.Current.UnfinishedToQueued && sessions.State.IsActive);
        sessions.EndSession("ending early on purpose here");
        await Settle();
        Check("m5t4: the record leaves the returned tasks out (ids stay unique) and counts them as taken off open",
            sessionTasks.History.LastOrDefault() is { UnfinishedToQueued: true } record && record.Tasks.Count == 1 && record.Tasks.All(t => t.IsDone)
            && record.DroppedOpen >= 3 && !record.AllDone);
        Check("m5t4: the open ones are back in Queued as the same tasks", new[] { T(12), T(13), T(14) }.All(id => Live(id)?.Bin == TaskBin.Queued),
            string.Join(",", new[] { T(12), T(13), T(14) }.Select(id => Live(id)?.Bin.ToString() ?? "gone")));
        Check("m5t4: the finished one is not back", Live(T(11)) is not { Bin: TaskBin.Queued });
        Check("m5t4: they left 'Unfinished from past sessions'", sessionTasks.PastUnfinished().All(p => p.Task.Id != T(12)));
        await actions.AddAsync(T(15), "another", TaskBin.Sort, null, null, null);
        await Settle();
        Check("m5t4: a later list change doesn't delete them (TombstoneConsumed's exception)", new[] { T(12), T(13), T(14) }.All(id => Live(id)?.Bin == TaskBin.Queued));

        // A plain end sends its open tasks back too (#51, ADR 95): to Next, as the same tasks; the record keeps them apart for goals only.
        await actions.MoveToSessionAsync([T(12)]);
        await Settle();
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await Settle();
        Check("m5t4: the returned task can join a later session", sessionTasks.Current.Tasks.Any(t => t.Id == T(12)) && sessionTasks.Current.SessionStart is not null);
        sessions.EndSession("ending early on purpose here");
        await Settle();
        Check("m5t4 (#51, ADR 95): a plain end sends it back to Next as the same task (not Queued)", Live(T(12))?.Bin == TaskBin.Next && !sessionTasks.Current.UnfinishedToQueued,
            Live(T(12))?.Bin.ToString() ?? "gone");
        Check("m5rev/end (#51): left open in the later session it is back in Next, not under 'Unfinished from past sessions' (no stale 'moved' record)",
            sessionTasks.PastUnfinished().All(p => p.Task.Id != T(12)) && sessionTasks.History.LastOrDefault()?.ReturnedOpen?.Any(t => t.Id == T(12)) == true);
        Check("m5rev/end: a task id is in one session record at most", sessionTasks.History.SelectMany(r => r.Tasks).Count(t => t.Id == T(12)) <= 1);

        // ---- M5 conflict fixes: Ctrl+Z right after a "Changed on both devices" pick ----
        Guid phoneId = Guid.Parse("33333333-0000-0000-0000-000000000003");
        string? undoBefore = actions.NextUndoText;
        await actions.AddAsync(T(31), "T0", TaskBin.Later, null, null, null); // Later: a Queued task sits in the draft checklist, which undo leaves alone
        await Settle();
        SyncTaskItem t0Copy = taskStore.Lists.Tasks.First(i => i.Id == T(31));
        await actions.RenameAsync(T(31), "A");
        await Settle();
        SyncTaskItem phoneCopy = TaskEdits.Edit(t0Copy, TaskField.Title, t0Copy.Task with { Title = "B" }, clock.GetUtcNow().AddMinutes(1), phoneId);
        await taskStore.ChangeAsync(null, (lists, _, _) => lists with { Tasks = lists.Tasks.Select(i => i.Id == T(31) ? TaskFieldMerge.MergeItem(i, phoneCopy) : i).ToList() });
        await Settle();
        TaskConflict? cf = Live(T(31))?.Conflicts?.FirstOrDefault();
        Check("m5conf: the synced phone copy opens a conflict (phone's B shown, A kept)", Live(T(31)) is { Title: "B" } && cf is { OtherValue: "A" }, Live(T(31))?.Title ?? "gone");
        bool picked = cf is not null && await actions.ResolveConflictAsync(T(31), cf, keepOther: true);
        await Settle();
        Check("m5conf: keep the other version", picked && Live(T(31)) is { Title: "A", Conflicts: null });
        Check("m5conf: the pick drops the task's undo entries (the rename is no longer next)", actions.NextUndoText == undoBefore, actions.NextUndoText ?? "none");
        await actions.UndoAsync();
        await Settle();
        Check("m5conf: Ctrl+Z right after the pick leaves the picked title alone", Live(T(31)) is { Title: "A", Conflicts: null }, Live(T(31))?.Title ?? "gone");

        // ---- M5 milestone review fixes ----
        // Undo with no session running: edits to Queued and This session tasks undo (the draft holds them, not a running session).
        await actions.AddAsync(T(51), "queued one", TaskBin.Queued, null, null, null);
        await Settle();
        await actions.RenameAsync(T(51), "queued renamed");
        await Settle();
        await actions.UndoAsync();
        await Settle();
        Check("m5rev/undo: no session: Ctrl+Z restores a renamed Queued task", Live(T(51)) is { Title: "queued one", Bin: TaskBin.Queued }, Live(T(51))?.Title ?? "gone");
        await actions.MoveToSessionAsync([T(51)]);
        await Settle();
        await actions.RenameAsync(T(51), "session renamed");
        await Settle();
        await actions.UndoAsync();
        await Settle();
        Check("m5rev/undo: no session: Ctrl+Z restores a renamed This session task", Live(T(51)) is { Title: "queued one", Bin: TaskBin.Session }, Live(T(51))?.Title ?? "gone");

        // Add anyway records only when needed: a move that fits with a reason records nothing.
        await actions.AddAsync(T(52), "second", TaskBin.Queued, null, null, null);
        await actions.AddAsync(T(53), "third", TaskBin.Queued, null, null, null);
        await Settle();
        TaskMoveOutcome fitWithReason = await actions.MoveToSessionAsync([T(52), T(53)], "a reason that wasn't needed");
        await Settle();
        Check("m5rev/limit: moves that fit go in", fitWithReason.Moved == 2 && sessionTasks.ActionsUsed == 3, $"{fitWithReason.Moved} {sessionTasks.ActionsUsed}");

        // Swap before a start: a draft task frees one place, so a 2-action newcomer is offered no row (nothing would be stranded).
        await actions.AddAsync(T(54), "two steps", TaskBin.Queued, null, null, null);
        await Settle();
        await taskStore.ChangeAsync(null, (lists, self, at) => lists with
        {
            Tasks = lists.Tasks.Select(i => i.Id == T(54)
                ? TaskEdits.Edit(i, TaskField.Steps, i.Task with { Steps = [new TaskStep(T(55), "s1", Focus: true), new TaskStep(T(56), "s2", Focus: true)] }, at, self)
                : i).ToList(),
        });
        await Settle();
        Check("m5rev/swap: draft: swapping one 1-action task out can't make room for 2 actions",
            Live(T(54))?.ActionCount == 2 && !sessionTasks.DraftSwapAdmits(T(51), 2) && sessionTasks.DraftSwapAdmits(T(51), 1));

        clock.Now += TimeSpan.FromMinutes(5); // its own start (over-limit adds are matched to a session by its start time)
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await Settle();
        DateTimeOffset start3 = sessionTasks.Current.SessionStart ?? default;
        Check("m5rev/limit: the unneeded reason was never recorded (allowance stays the cap)",
            sessionTasks.OverLimitCount(start3) == 0 && sessionTasks.ActionAllowance == 3, $"{sessionTasks.OverLimitCount(start3)}");
        var slots = sessionTasks.Slots;
        Check("m5rev/swap: running at the cap: freeing a place admits a task", slots.Count == 3 && sessionTasks.SwapAdmits(slots[0], null));
        TaskMoveOutcome over = await actions.MoveToSessionAsync([T(54)], "the client asked for it today");
        await Settle();
        slots = sessionTasks.Slots;
        Check("m5rev/swap: over the cap with an approved add, freeing one place doesn't admit another task",
            over.Moved == 1 && sessionTasks.ActionAllowance == 4 && sessionTasks.ActionsUsed == 4 && !sessionTasks.SwapAdmits(slots[0], null),
            $"{over.Moved} {sessionTasks.ActionAllowance} {sessionTasks.ActionsUsed}");
        Check("m5rev/swap: ...but it admits a step into focus (the approved add's place)",
            sessionTasks.SwapAdmits(slots[0], T(56)) && await sessionTasks.FocusStepAsync(T(56)) == AccountabiliBuddy.Core.Tasks.SessionFocusResult.Full);
        Check("m5rev/undo: a running session's task is still left alone by undo", sessionTasks.IsInRunningChecklist(T(51)) && !sessionTasks.IsInRunningChecklist(T(15)));
        sessions.EndSession("ending early on purpose here");
        await Settle();

        // ---- M5 re-check: an unreadable task list (store set, not active) ----
        {
            string dir2 = DataDirGuard.NewFolder("appdb2");
            var db2 = new LocalDatabase(dir2);
            var store2 = new SqliteJsonDocumentStore(db2, clock);
            var config2 = new ConfigurationService(new SqliteProfileStore(db2, clock), store2, clock);
            var engine2 = new SessionEngine(clock);
            var sessions2 = new SessionController(engine2, config2, clock);
            var closed = new TaskStore(store2, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock);
            var later2 = new LaterStore(store2, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock);
            later2.LoadBlocking();
            later2.UseTaskStore(closed);
            bool refused = false;
            later2.AddRefused += (_, _) => refused = true;
            SyncLaterItem? kept = await later2.AddAsync("into later", null, null, null, null, "a note", null);
            Check("m5re/later: an add to Later with the task list unreadable is refused and said (not dropped unseen)", kept is null && refused && !closed.IsActive);

            var sessionTasks2 = new SessionTasksService(store2, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), sessions2, clock);
            sessionTasks2.LoadBlocking();
            sessionTasks2.UseTaskStore(closed);
            await sessionTasks2.AddAsync("left open", null);
            await Settle();
            clock.Now += TimeSpan.FromMinutes(5);
            sessions2.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
            await Settle();
            bool started = sessionTasks2.Current.SessionStart is not null && sessionTasks2.Current.Tasks.Count == 1;
            await sessionTasks2.MarkRestUnfinishedAtEndAsync();
            sessions2.EndSession("ending early on purpose here");
            await Settle();
            Check("m5re/end: with the task list unreadable the record keeps the open task (it can't go back to Queued) and drops the outcome",
                started && sessionTasks2.History.LastOrDefault() is { UnfinishedToQueued: false } r2 && r2.Tasks.Count == 1 && !r2.Tasks[0].IsDone,
                $"{started} {sessionTasks2.History.Count}");
            Check("m5re/end: ...so it is offered from past sessions", sessionTasks2.PastUnfinished().Any(p => p.Task.Title == "left open"));
        }

        // ---- M6 task 1: the reminder cards' actions (Add to Queued, Start session's result, a test ring) ----
        {
            string dir3 = DataDirGuard.NewFolder("appdb3");
            var db3 = new LocalDatabase(dir3);
            var store3 = new SqliteJsonDocumentStore(db3, clock);
            var config3 = new ConfigurationService(new SqliteProfileStore(db3, clock), store3, clock);
            var sessions3 = new SessionController(new SessionEngine(clock), config3, clock);
            var settings3 = new TaskSettingsService(store3, clock, sessions3, () => wait);
            settings3.LoadBlocking();
            var taskStore3 = new TaskStore(store3, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => T(1) };
            taskStore3.ActivateBlocking(
                AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
                new Dictionary<Guid, Guid>());
            var sessionTasks3 = new SessionTasksService(store3, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), sessions3, clock);
            sessionTasks3.LoadBlocking();
            sessionTasks3.Settings = settings3;
            var settled3 = new PastSettledStore(store3, clock);
            settled3.LoadBlocking();
            sessionTasks3.PastSettled = settled3;
            sessionTasks3.UseTaskStore(taskStore3);
            var actions3 = new TaskActionsService(taskStore3, sessionTasks3, clock);
            var remSettings = new TaskReminderSettingsService(store3);
            remSettings.LoadBlocking();
            var reminders = new TaskReminderService(taskStore3, remSettings, store3, clock) { Actions = actions3 };
            reminders.LoadBlocking();
            TaskItem? Live3(Guid id) => taskStore3.Lists.Tasks.FirstOrDefault(item => item.Id == id && item.Task.IsLive)?.Task;

            await actions3.AddAsync(T(61), "snoozed on the shelf", TaskBin.Later, null, null, null);
            await actions3.AddAsync(T(62), "start me", TaskBin.Queued, null, null, null);
            DateTimeOffset at = clock.GetUtcNow().AddMinutes(1);
            await actions3.AddReminderAsync(T(61), TaskReminder.Absolute, at, TaskCalendarDestination.Nowhere);
            await actions3.AddReminderAsync(T(62), TaskReminder.Absolute, at, TaskCalendarDestination.Nowhere);
            await Settle();
            clock.Now += TimeSpan.FromMinutes(2);
            reminders.Refresh();
            Check("m6t1: both reminders are due", reminders.Pending.Count == 2, reminders.Pending.Count.ToString());
            for (int i = 0; i < 3; i++)
            {
                TaskReminderEntry due61 = reminders.Pending.First(entry => entry.TaskId == T(61));
                await reminders.SnoozeAsync(due61, clock.GetUtcNow().AddMinutes(1));
                clock.Now += TimeSpan.FromMinutes(2);
                reminders.Refresh();
            }

            TaskReminderEntry? nudged = reminders.Pending.FirstOrDefault(entry => entry.TaskId == T(61));
            Check("m6t1: snoozed 3 times on the Shelf, the card offers Add to Queued",
                nudged is not null && TaskReminderCard.ShowsNudge(nudged, Live3(T(61))?.Bin), $"{nudged?.SnoozeCount} {Live3(T(61))?.Bin}");
            if (nudged is not null)
            {
                await reminders.QueueAsync(nudged);
                await Settle();
            }

            Check("m6t1: Add to Queued moves the task to Queued and the reminder stops ringing",
                Live3(T(61))?.Bin == TaskBin.Queued && reminders.Pending.All(entry => entry.TaskId != T(61))
                && Live3(T(61))?.Reminders?[0].Occurrences?.LastOrDefault()?.Status == TaskReminderStatus.Dismissed,
                $"{Live3(T(61))?.Bin} {reminders.Pending.Count} {Live3(T(61))?.Reminders?[0].Occurrences?.LastOrDefault()?.Status}");

            reminders.RingTest(T(62));
            TaskReminderEntry test = reminders.Pending[0];
            bool testMoved = await reminders.StartAsync(test);
            Check("m6t1: a test ring's Start session moves nothing and reports it", !testMoved && Live3(T(62))?.Bin == TaskBin.Queued);
            TaskReminderEntry due62 = reminders.Pending.First(entry => entry.TaskId == T(62));
            bool moved = await reminders.StartAsync(due62);
            await Settle();
            Check("m6t1: Start session with no session running puts the task in This session (and says so: the start controls open)",
                moved && Live3(T(62))?.Bin == TaskBin.Session && !sessions3.State.IsActive && reminders.Pending.Count == 0,
                $"{moved} {Live3(T(62))?.Bin} {reminders.Pending.Count}");

            // M6 review: a Start that finds This session full leaves the reminder up (it rings on); a Can't miss is never queued.
            for (int n = 63; n <= 66; n++)
            {
                await actions3.AddAsync(T(n), "task " + n, TaskBin.Queued, null, null, null);
            }

            await Settle();
            await actions3.MoveToSessionAsync([T(63), T(64)]);
            await actions3.AddReminderAsync(T(65), TaskReminder.Absolute, clock.GetUtcNow().AddMinutes(1), TaskCalendarDestination.Nowhere);
            await actions3.AddReminderAsync(T(66), TaskReminder.Absolute, clock.GetUtcNow().AddMinutes(1), TaskCalendarDestination.Nowhere);
            await actions3.SetCantMissAsync([T(66)], true);
            await Settle();
            clock.Now += TimeSpan.FromMinutes(2);
            reminders.Refresh();
            Guid? fullFor = null;
            reminders.SessionFull += (_, id) => fullFor = id;
            TaskReminderEntry? due65 = reminders.Pending.FirstOrDefault(entry => entry.TaskId == T(65));
            bool moved65 = due65 is not null && await reminders.StartAsync(due65);
            await Settle();
            Check("m6rev: Start with This session full leaves the task, keeps the reminder up and ringing, and offers the swap",
                due65 is not null && !moved65 && Live3(T(65))?.Bin == TaskBin.Queued && fullFor == T(65)
                && Live3(T(65))?.Reminders?[0].Occurrences?.LastOrDefault()?.Status is null or TaskReminderStatus.Up
                && reminders.Pending.Any(entry => entry.TaskId == T(65)),
                $"{due65 is null} {moved65} {Live3(T(65))?.Bin} {fullFor} {Live3(T(65))?.Reminders?[0].Occurrences?.LastOrDefault()?.Status}");
            TaskReminderEntry? due66 = reminders.Pending.FirstOrDefault(entry => entry.TaskId == T(66));
            if (due66 is not null)
            {
                await reminders.QueueAsync(due66 with { SnoozeCount = 3 });
                await Settle();
            }

            Check("m6rev: Add to Queued never handles a Can't miss",
                due66 is { CantMiss: true } && Live3(T(66))?.Reminders?[0].Occurrences?.LastOrDefault()?.Status is null or TaskReminderStatus.Up
                && reminders.Pending.Any(entry => entry.TaskId == T(66)));
            reminders.Dispose();
        }

        // ---- M6 task 2: the toasts' kinds (Undo, explanations) as the page's toast reads them ----
        {
            var toasts = new List<TaskToastEventArgs>();
            void OnToast(object? sender, TaskToastEventArgs e) => toasts.Add(e);
            actions.Toast += OnToast;
            await actions.AddAsync(T(71), "toast me", TaskBin.Later, null, null, null);
            await Settle();
            toasts.Clear();
            await actions.RenameAsync(T(71), "toasted");
            await Settle();
            Check("m6t2: an action's toast offers Undo and is no explanation (6 s)", toasts.Count == 1 && toasts[0].CanUndo && !toasts[0].Explains
                && TaskToastTiming.For(TaskToastTiming.LengthOf(toasts[0].CanUndo, toasts[0].Explains)) == TimeSpan.FromSeconds(6));
            toasts.Clear();
            await actions.UndoAsync();
            await Settle();
            Check("m6t2: a plain undo says Undone, no Undo of its own, plain (4 s)", toasts.Count == 1 && toasts[0].Text == TaskToasts.Undone && !toasts[0].CanUndo
                && !toasts[0].Explains, string.Join(" | ", toasts.Select(t => t.Text)));
            await actions.RenameAsync(T(71), "renamed again");
            await Settle();
            await taskStore.ChangeAsync(null, (lists, self, now) => TaskActions.Delete(lists, [T(71)], now, self).Lists);
            await Settle();
            toasts.Clear();
            await actions.UndoAsync();
            await Settle();
            Check("m6t2: an undo that couldn't put it back explains why (7 s)", toasts.Count == 1 && toasts[0].Text == TaskToasts.ChangedSince && toasts[0].Explains,
                string.Join(" | ", toasts.Select(t => t.Text + ":" + t.Explains)));
            toasts.Clear();
            actions.Say("Swapped · something", explains: true);
            actions.Say("Back to planning");
            Check("m6t2: Say keeps its explanation flag", toasts.Count == 2 && toasts[0].Explains && !toasts[1].Explains && !toasts[0].CanUndo);
            actions.Toast -= OnToast;
        }

        // ---- M7 task 1: Settings › Tasks (session layout rules, reset, new settings, default time limit, the page) ----
        {
            string dir7 = DataDirGuard.NewFolder("appdb7");
            var db7 = new LocalDatabase(dir7);
            var store7 = new SqliteJsonDocumentStore(db7, clock);
            var config7 = new ConfigurationService(new SqliteProfileStore(db7, clock), store7, clock);
            var engine7 = new SessionEngine(clock);
            var sessions7 = new SessionController(engine7, config7, clock);
            var s7 = new TaskSettingsService(store7, clock, sessions7, () => wait);
            s7.LoadBlocking();
            MethodInfo apply7 = typeof(TaskSettingsService).GetMethod("ApplyPendingIfReady", BindingFlags.NonPublic | BindingFlags.Instance)!;
            void Apply7() => apply7.Invoke(s7, null);

            TaskSettings old7 = JsonSerializer.Deserialize<TaskSettings>("{\"sessionActions\":3,\"nextStepTakesSlot\":true,\"compactInSession\":false}", SyncJson.Options)!;
            Check("m7t1: a document saved before M7 reads the new settings' defaults (Dot, 25 min, title help on, age on, nothing waiting)",
                old7.LabelStyle == TaskLabelStyle.UnderTask && old7.DefaultTimeLimitMinutes == 25 && old7.NewTaskTimeLimit == 25 && old7.SuggestShorterTitles
                && old7.ShowAgeOnRows && old7.PendingCompactInSession is null && !old7.CompactInSession);

            // Compact rows: off is looser (waits), on is stricter (at once, drops the wait).
            Check("m7t1: Compact off waits; the setting stays on", await s7.SetCompactInSessionAsync(false) && s7.Current.CompactInSession
                && s7.Current.PendingCompactInSession == false && s7.Current.PendingCompactFrom == clock.GetUtcNow() + wait);
            Check("m7t1: Compact on again drops the wait at once", await s7.SetCompactInSessionAsync(true) && s7.Current.CompactInSession && s7.Current.PendingCompactInSession is null);
            await s7.SetCompactInSessionAsync(false);
            clock.Now += wait + TimeSpan.FromSeconds(1);
            Apply7();
            Check("m7t1: after the wait with no session, Compact off takes effect", !s7.Current.CompactInSession && s7.Current.PendingCompactInSession is null);
            Check("m7t1: Compact on from off is at once", await s7.SetCompactInSessionAsync(true) && s7.Current.CompactInSession);

            // Hide the Shelf and the session view, same rules.
            Check("m7t1: showing the Shelf waits", await s7.SetHideShelfInSessionAsync(false) && s7.Current.HideShelfInSession && s7.Current.PendingHideShelfInSession == false);
            Check("m7t1: Grouped waits (looser than Quiet)", await s7.SetSessionViewAsync(SessionTaskView.Grouped) && s7.Current.SessionView == SessionTaskView.Quiet
                && s7.Current.PendingSessionView == SessionTaskView.Grouped);
            clock.Now += wait + TimeSpan.FromSeconds(1);
            Apply7();
            Check("m7t1: both apply after the wait", !s7.Current.HideShelfInSession && s7.Current.SessionView == SessionTaskView.Grouped
                && s7.Current.PendingHideShelfInSession is null && s7.Current.PendingSessionView is null);
            Check("m7t1: Quiet from Grouped is at once", await s7.SetSessionViewAsync(SessionTaskView.Quiet) && s7.Current.SessionView == SessionTaskView.Quiet);
            Check("m7t1: IsLooserView reads Quiet -> Grouped only", TaskSettingsService.IsLooserView(SessionTaskView.Quiet, SessionTaskView.Grouped)
                && !TaskSettingsService.IsLooserView(SessionTaskView.Grouped, SessionTaskView.Quiet) && !TaskSettingsService.IsLooserView(SessionTaskView.Quiet, SessionTaskView.Quiet));

            // During a session: looser refused, stricter at once.
            await s7.SetHideShelfInSessionAsync(true);
            await s7.SetSessionActionsAsync(2);
            Check("m7t1: a session starts", sessions7.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
            Check("m7t1: during a session Compact off, the Shelf shown, Grouped and more actions are refused",
                !await s7.SetCompactInSessionAsync(false) && !await s7.SetHideShelfInSessionAsync(false) && !await s7.SetSessionViewAsync(SessionTaskView.Grouped)
                && !await s7.SetSessionActionsAsync(4) && s7.Current.CompactInSession && s7.Current.HideShelfInSession && s7.Current.SessionView == SessionTaskView.Quiet
                && s7.Current.PendingCompactInSession is null && s7.Current.PendingSessionView is null && s7.Current.SessionActions == 2);
            string? resetNote = await s7.ResetAsync();
            Check("m7t1: a reset during a session refuses the looser default (3 actions) and says so", resetNote is not null && s7.Current.SessionActions == 2
                && s7.Current.PendingSessionActions is null, resetNote ?? "");
            string? restoreNote = await s7.RestoreAsync(TaskSettings.Default with { CompactInSession = false }, GuidanceMode.Guarding);
            Check("m7t1: a restore during a session can't turn Compact off", restoreNote is not null && s7.Current.CompactInSession, restoreNote ?? "");
            engine7.EndSession();

            // Display settings: at once, in either direction.
            await s7.SetLabelStyleAsync(TaskLabelStyle.PillBefore);
            await s7.SetDefaultTimeLimitAsync(50);
            await s7.SetSuggestShorterTitlesAsync(false);
            await s7.SetShowAgeOnRowsAsync(false);
            Check("m7t1: label style, time limit, title help and age apply at once", s7.Current.LabelStyle == TaskLabelStyle.PillBefore
                && s7.Current.DefaultTimeLimitMinutes == 50 && !s7.Current.SuggestShorterTitles && !s7.Current.ShowAgeOnRows);
            await s7.SetDefaultTimeLimitAsync(0);
            Check("m7t1: time limit None gives new tasks none", s7.Current.NewTaskTimeLimit is null);
            await s7.SetDefaultTimeLimitAsync(99999);
            Check("m7t1: a huge time limit is held to a day", s7.Current.DefaultTimeLimitMinutes == AccountabiliBuddy.Core.Domain.SessionChecklist.MaxEstimateMinutes);

            // Reset with no session: looser defaults wait, stricter and display ones at once, markers kept.
            var marker = new ProjectMarkerPattern("⟦", "⟧");
            var declined = new ProjectMarkerPattern("", "»");
            await s7.SetCustomMarkersAsync([marker]);
            await s7.DeclineMarkerAsync(declined);
            await s7.SetCompactInSessionAsync(false);
            clock.Now += wait + TimeSpan.FromSeconds(1);
            Apply7();
            string? resetNote2 = await s7.ResetAsync();
            Check("m7t1: reset puts the display settings back at once and keeps taught and declined markers",
                s7.Current.LabelStyle == TaskLabelStyle.UnderTask && s7.Current.DefaultTimeLimitMinutes == 25 && s7.Current.SuggestShorterTitles && s7.Current.ShowAgeOnRows
                && s7.Current.CompactInSession && s7.Current.CustomMarkers is { Count: 1 } && s7.Current.DeclinedMarkers is { Count: 1 });
            Check("m7t1: reset's looser default (3 actions from 2) waits and the note says so",
                resetNote2 is not null && s7.Current.SessionActions == 2 && s7.Current.PendingSessionActions == 3, resetNote2 ?? "");
            await s7.ForgetDeclinedMarkerAsync(declined);
            Check("m7t1: forgetting a No clears it", s7.Current.DeclinedMarkers is null && s7.Current.CustomMarkers is { Count: 1 });

            // ProductaBuddy's copy keeps its own layout and follows the same rules.
            Check("m7t1: ProductaBuddy copy: Compact off waits there, AccountabiliBuddy's untouched",
                await s7.SetCompactInSessionAsync(false, GuidanceMode.Companion)
                && (await store7.LoadAsync<TaskSettings>(ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Companion)))!.PendingCompactInSession == false
                && s7.Current.PendingCompactInSession is null);

            // "New reminders start at: None" is kept.
            var rs7 = new TaskReminderSettingsService(store7);
            rs7.LoadBlocking();
            await rs7.UpdateAsync(current => current with { NewReminderRule = TaskReminderSettings.NoNewReminder });
            var rs7b = new TaskReminderSettingsService(store7);
            rs7b.LoadBlocking();
            Check("m7t1: New reminders start at None is saved and read back", rs7b.Current.NewReminderRule == TaskReminderSettings.NoNewReminder);

            // The add with a default time limit (through the task actions).
            Check("m7t1: an add with the default time limit has it; one without has none",
                await actions.AddAsync(T(81), "timed", TaskBin.Later, null, null, null, estimateMinutes: 25)
                && await actions.AddAsync(T(82), "untimed", TaskBin.Later, null, null, null)
                && Live(T(81))?.EstimateMinutes == 25 && Live(T(82))?.EstimateMinutes is null);

            // The page: a looser pick shows the value in effect and its wait; during a session it is refused and said.
            var page = new AccountabiliBuddy.App.ViewModels.TaskSettingsViewModel(s7, rs7, null, null, null, clock) { LooserWait = () => wait };
            page.Load();
            Check("m7t1/page: reads the active copy", page.CompactInSession && page.HideShelfInSession && page.ActionsIndex == 0 && page.HasActionsPending
                && page.TimeLimitIndex == 2 && page.LabelStyleIndex == 0 && page.NewReminderIndex == 0, $"{page.ActionsIndex} {page.ActionsPending} {page.TimeLimitIndex}");
            page.CompactInSession = false;
            await Task.Delay(200);
            Check("m7t1/page: Compact off shows on (in effect) with the wait under the row", page.CompactInSession && page.HasCompactPending
                && page.CompactPending.Contains("Compact rows off at") && page.CompactPending.Contains("10 min") && !page.HasStatus, page.CompactPending);
            sessions7.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
            page.SetLocked(true);
            page.SessionViewIndex = 1;
            await Task.Delay(200);
            Check("m7t1/page: Grouped during a session is refused, said, and the row shows Quiet", page.SessionViewIndex == 0 && page.HasStatus && page.IsLocked
                && s7.Current.SessionView == SessionTaskView.Quiet, page.StatusText);
            page.SessionViewIndex = 0;
            engine7.EndSession();
            page.SetLocked(false);
            page.TimeLimitIndex = 4;
            page.CustomTimeLimit = 40;
            await Task.Delay(200);
            Check("m7t1/page: Custom time limit saves its minutes", s7.Current.DefaultTimeLimitMinutes == 40, s7.Current.DefaultTimeLimitMinutes.ToString());
            page.LabelStyleIndex = 2;
            page.NewReminderIndex = 2;
            await Task.Delay(200);
            Check("m7t1/page: label style and new reminder rule save", s7.Current.LabelStyle == TaskLabelStyle.PillBefore && rs7.Current.NewReminderRule == TaskReminder.TenMinutesBefore);
            Check("m7t1/page: a marker with letters is refused with a reason", await AddMarker(page, "a", "b") && page.HasMarkerProblem && s7.Current.CustomMarkers is { Count: 1 });
            Check("m7t1/page: a marker of symbols is added", await AddMarker(page, "", "›") && !page.HasMarkerProblem && s7.Current.CustomMarkers is { Count: 2 });

            static async Task<bool> AddMarker(AccountabiliBuddy.App.ViewModels.TaskSettingsViewModel page, string open, string close)
            {
                page.NewMarkerOpen = open;
                page.NewMarkerClose = close;
                await page.AddMarkerCommand.ExecuteAsync(null);
                return true;
            }

            // The Settings list: a row hidden while unavailable, whatever the search says.
            var row = new AccountabiliBuddy.App.ViewModels.SettingsRowViewModel(AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks, "Tasks", Material.Icons.MaterialIconKind.CheckboxMarkedOutline, "")
            {
                IsAvailable = false,
            };
            Check("m7t1/list: an unavailable row isn't shown; available and listed is", !row.IsShownInList && (row.IsAvailable = true) && row.IsShownInList
                && !(row.IsListed = false) && !row.IsShownInList);
            var converter = AccountabiliBuddy.App.ViewModels.SettingsSectionIs.Instance;
            Check("m7t1/list: pages are picked by section, not place",
                converter.Convert(AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks, typeof(bool), AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks, System.Globalization.CultureInfo.InvariantCulture) is true
                && converter.Convert(AccountabiliBuddy.App.ViewModels.SettingsSection.Guards, typeof(bool), AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks, System.Globalization.CultureInfo.InvariantCulture) is false
                && converter.Convert(null, typeof(bool), AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks, System.Globalization.CultureInfo.InvariantCulture) is false);
        }
    }
}
