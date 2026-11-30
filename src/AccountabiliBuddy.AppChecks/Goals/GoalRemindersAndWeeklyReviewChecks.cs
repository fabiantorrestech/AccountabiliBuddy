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

/// <summary>Round 2 R5b2: goal reminders through the task reminder engine; the weekly goals review (own temp database; real services).</summary>
internal static class GoalRemindersAndWeeklyReviewChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var store = w.Store;
        var engine = w.Engine;
        var service = w.Service;
        var b2Protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string b2Dir = DataDirGuard.NewFolder("r5b2");
        DateTime b2Local = new(2026, 11, 12, 7, 0, 0); // Thu 7:00 AM; the week (Sunday start) began Sun Nov 8
        var b2Clock = new Clock(new DateTimeOffset(b2Local, TimeZoneInfo.Local.GetUtcOffset(b2Local)));
        DateTimeOffset B2At(DateOnly day, int hour, int minute = 0)
        {
            DateTime local = day.ToDateTime(new TimeOnly(hour, minute));
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var b2Db = new LocalDatabase(b2Dir);
        var b2Docs = new SqliteJsonDocumentStore(b2Db, b2Clock);
        var b2Config = new ConfigurationService(new SqliteProfileStore(b2Db, b2Clock), b2Docs, b2Clock);
        var b2Sessions = new SessionController(new SessionEngine(b2Clock), b2Config, b2Clock);
        var b2TaskSettings = new TaskSettingsService(b2Docs, b2Clock, b2Sessions, () => TimeSpan.FromMinutes(10));
        b2TaskSettings.LoadBlocking();
        var b2Tasks = new TaskStore(b2Docs, b2Protector, b2Clock) { SelfId = () => Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001") };
        b2Tasks.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, b2Clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var b2SessionTasks = new SessionTasksService(b2Docs, b2Protector, b2Sessions, b2Clock);
        b2SessionTasks.LoadBlocking();
        b2SessionTasks.Settings = b2TaskSettings;
        var b2Settled = new PastSettledStore(b2Docs, b2Clock);
        b2Settled.LoadBlocking();
        b2SessionTasks.PastSettled = b2Settled;
        b2SessionTasks.UseTaskStore(b2Tasks);
        var b2Actions = new TaskActionsService(b2Tasks, b2SessionTasks, b2Clock);
        bool b2Session = false;
        var b2RemSettings = new TaskReminderSettingsService(b2Docs, b2Clock, () => b2Session, () => TimeSpan.FromMinutes(10));
        b2RemSettings.LoadBlocking();
        var b2Reminders = new TaskReminderService(b2Tasks, b2RemSettings, b2Docs, b2Clock) { Actions = b2Actions, SessionRunning = () => b2Session };
        b2Reminders.LoadBlocking();
        b2Reminders.Start();

        var b2Daily = new GoalService(b2Docs);
        b2Daily.LoadBlocking();
        var b2Store = new GS.GoalStore(b2Docs, b2Protector, b2Clock);
        GS.GoalsMigration.RunBlocking(b2Db, b2Store, b2Clock, b2Dir);
        bool b2Pb = false;
        var b2Goals = new GS.GoalsService(b2Store, b2Daily, b2Sessions, b2Clock, () => b2Pb, () => false, () => TimeSpan.FromMinutes(10));
        var b2Data = new GS.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, b2Store, b2Clock);
        await b2Data.ReloadAsync();
        DateOnly b2Today = DateOnly.FromDateTime(b2Local);
        G.GoalSourceRule B2Hand() => new(Guid.NewGuid(), G.GoalSourceType.Hand);
        G.Goal B2Habit(Guid id, string name, double position) => new(id, GS.GoalDefaults.WorkAreaId, name, "self_improvement", "#2A9D8F", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Day, null, G.GoalUnit.YesNo), [B2Hand()], B2At(b2Today.AddDays(-20), 9), position, b2Clock.Now);
        Guid floss = Guid.NewGuid();
        Guid stretch = Guid.NewGuid();
        Guid water = Guid.NewGuid();
        Guid readGoal = Guid.NewGuid();
        await b2Goals.AddGoalAsync(B2Habit(floss, "Floss", 1));
        await b2Goals.AddGoalAsync(B2Habit(stretch, "Stretch", 2));
        await b2Goals.AddGoalAsync(B2Habit(water, "Water", 3));
        await b2Goals.AddGoalAsync(B2Habit(readGoal, "Read", 4));
        await b2Goals.PauseGoalAsync(readGoal);
        // Floss: ticked Sun to Tue, Wednesday missed (it drops below pace with yesterday). Stretch: ticked every day this week and today.
        var b2Ticks = new List<G.GoalEntry>();
        b2Ticks.AddRange(Enumerable.Range(2, 3).Select(back => new G.GoalEntry(Guid.NewGuid(), floss, b2Today.AddDays(-back), null, 1, G.GoalEntrySource.Hand, B2At(b2Today.AddDays(-back), 21))));
        b2Ticks.AddRange(Enumerable.Range(0, 5).Select(back => new G.GoalEntry(Guid.NewGuid(), stretch, b2Today.AddDays(-back), null, 1, G.GoalEntrySource.Hand, B2At(b2Today.AddDays(-back), back == 0 ? 6 : 21))));
        await b2Store.ChangeAsync(null, (lists, _) => lists with { Entries = [.. lists.Entries, .. b2Ticks] });
        G.GoalReminder B2Reminder(Guid goalId, int hour, int minute, bool skip, bool nudge, string? reason = null) =>
            new(Guid.NewGuid(), goalId, G.GoalReminderDays.EveryDay, new TimeOnly(hour, minute), 1, default, Reason: reason, SkipWhenDone: skip, NudgeWhenBehind: nudge);
        G.GoalReminder flossReminder = B2Reminder(floss, 20, 0, true, true, "if not done yet");
        G.GoalReminder stretchReminder = B2Reminder(stretch, 7, 30, true, false);
        G.GoalReminder waterReminder = B2Reminder(water, 7, 30, true, false, "if not done yet");
        G.GoalReminder readReminder = B2Reminder(readGoal, 7, 30, false, true);
        foreach (G.GoalReminder reminder in new[] { flossReminder, stretchReminder, waterReminder, readReminder })
        {
            await b2Goals.SaveReminderAsync(reminder);
        }

        await b2Data.ReloadAsync();
        var b2Source = new GS.GoalReminderSource(b2Goals, b2Data, b2Clock);
        b2Reminders.AddSource(b2Source);
        List<TaskReminderEntry> GoalPending() => b2Reminders.Pending.Where(entry => entry.Origin == TaskReminderOrigin.Goal).ToList();
        void B2Move(DateOnly day, int hour, int minute)
        {
            b2Clock.Now = B2At(day, hour, minute);
            b2Reminders.Refresh();
        }

        B2Move(b2Today, 7, 15);
        bool quietBefore = GoalPending().Count == 0;
        B2Move(b2Today, 7, 31);
        List<TaskReminderEntry> at731 = GoalPending();
        Check("r5b2/ring: a goal reminder rings at its time through the shared engine (nothing before 7:30 AM; Water at 7:31, a goal entry, never Can't miss)",
            quietBefore && at731.Count == 1 && at731[0].TaskId == water && at731[0].ReminderId == waterReminder.Id && !at731[0].CantMiss
            && b2Reminders.SourceOf(at731[0]) == b2Source, string.Join(", ", at731.Select(entry => entry.TaskId)));
        Check("r5b2/skip: 'Skip when done' is checked when it comes due: Stretch was ticked today, so it doesn't ring and is marked skipped",
            at731.All(entry => entry.TaskId != stretch)
            && b2Store.ReminderState.Marks.Values.Count(mark => mark.Kind == GS.GoalReminderMarkKind.Skipped) == 1);
        await b2Goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), stretch, b2Today, null, 0, G.GoalEntrySource.Hand, b2Clock.Now));
        await b2Data.ReloadAsync();
        B2Move(b2Today, 7, 35);
        Check("r5b2/skip: a skipped occurrence stays skipped when the goal is unticked later (checked once, at ring time)", GoalPending().All(entry => entry.TaskId != stretch));
        Check("r5b2/paused: a goal paused today sends nothing (its 7:30 AM reminder doesn't ring, and no nudge)",
            b2Reminders.Pending.All(entry => entry.TaskId != readGoal));

        GS.GoalReminderSource source = b2Source;
        AccountabiliBuddy.App.Services.Reminders.ReminderSourceCard? waterCard = source.Card(at731[0]);
        Check("r5b2/card: the goal card shows its name, reason and progress, Tick today as the quick log and Open goal",
            waterCard is { Title: "Water", Reason: "if not done yet", PrimaryText: "Tick today", OpenText: "Open goal" } && waterCard.Meta.StartsWith("Not yet", StringComparison.Ordinal)
            && waterCard.Head.StartsWith("Goal reminder · 7:30 AM", StringComparison.Ordinal), $"{waterCard?.Title} {waterCard?.Meta} {waterCard?.Head}");

        await b2Reminders.SnoozeAsync(at731[0], b2Clock.Now.AddMinutes(10));
        bool snoozedAway = GoalPending().Count == 0;
        B2Move(b2Today, 7, 46);
        TaskReminderEntry? back = GoalPending().FirstOrDefault();
        Check("r5b2/snooze: the engine's snooze snoozes a goal reminder (gone, then back 10 min later, marked snoozed once)",
            snoozedAway && back is { Status: TaskReminderStatus.Snoozed, SnoozeCount: 1 } && back.TaskId == water);
        if (back is not null)
        {
            await source.PrimaryAsync(back);
            await b2Data.ReloadAsync();
            b2Reminders.Refresh();
        }

        bool waterTicked = b2Store.Lists.Entries.Any(entry => entry.GoalId == water && entry.Day == b2Today && entry.Value == 1 && entry.Source == G.GoalEntrySource.Hand);
        B2Move(b2Today, 8, 30);
        Check("r5b2/card: Tick today ticks the goal for today (a hand entry) and the reminder is handled (it rings once)",
            waterTicked && GoalPending().Count == 0);

        // The nudge: Floss dropped below pace with yesterday (Wednesday missed), so it rings once at 9:00 AM.
        B2Move(b2Today, 8, 59);
        bool noNudgeYet = GoalPending().Count == 0;
        B2Move(b2Today, 9, 5);
        List<TaskReminderEntry> nudges = GoalPending();
        Check("r5b2/nudge: 'Nudge when behind' rings once the morning after the goal drops below pace (Floss at 9:00 AM; not Stretch, on track and without the rule)",
            noNudgeYet && nudges.Count == 1 && nudges[0].TaskId == floss && nudges[0].Rule == GS.GoalReminderSource.NudgeRule
            && source.Card(nudges[0])?.Head.StartsWith("Goal nudge · behind this week", StringComparison.Ordinal) == true,
            string.Join(", ", nudges.Select(entry => entry.TaskId + ":" + entry.Rule)));
        if (nudges.Count == 1)
        {
            await b2Reminders.DismissAsync(nudges[0]);
        }

        B2Move(b2Today, 9, 30);
        bool goneToday = GoalPending().Count == 0;
        B2Move(b2Today.AddDays(1), 9, 5);
        bool noSecond = GoalPending().All(entry => entry.Rule != GS.GoalReminderSource.NudgeRule);
        Check("r5b2/nudge: it fires once: dismissed it is gone, and the next morning (still behind, no new drop) brings no second nudge",
            goneToday && noSecond && !G.GoalNudge.DroppedBehind(b2Goals.Lists.Goals.First(goal => goal.Id == floss), b2Data.Current, b2Today.AddDays(1), G.GoalWeekStart.Sunday));

        // Per-mode defaults (§5.10): Nudge when behind on in AB, off in PB; skip when done on in both. PB rings quietly, AB doesn't.
        var abEditor = new AccountabiliBuddy.App.ViewModels.GoalRemindersEditorViewModel(false);
        abEditor.Load([], GS.GoalReminderDefaults.Default, b2Today, null);
        var pbEditor = new AccountabiliBuddy.App.ViewModels.GoalRemindersEditorViewModel(true);
        pbEditor.Load([], GS.GoalReminderDefaults.Default, b2Today, null);
        bool abLoud = !source.RingsQuietly(at731[0]);
        b2Pb = true;
        bool pbQuiet = source.RingsQuietly(at731[0]);
        b2Pb = false;
        Check("r5b2/modes: per-mode defaults: a new reminder nudges by default in AB, not in PB (skip when done on in both); AB rings like a task reminder, PB once quietly",
            abEditor.NudgeWhenBehind && !pbEditor.NudgeWhenBehind && abEditor.SkipWhenDone && pbEditor.SkipWhenDone && abLoud && pbQuiet);

        // During a session, "Wait until the session ends" holds goal reminders like task reminders; both come after it ends, the task's first.
        DateOnly friday = b2Today.AddDays(1);
        b2Clock.Now = B2At(friday, 7, 0);
        Guid b2Task = Guid.Parse("bbbbbbbb-0000-0000-0000-000000005201");
        await b2Actions.AddAsync(b2Task, "send the invoice", TaskBin.Queued, null, null, null);
        await b2Actions.AddReminderAsync(b2Task, TaskReminder.Absolute, B2At(friday, 7, 40), TaskCalendarDestination.Nowhere);
        await Task.Delay(150);
        b2Session = true;
        B2Move(friday, 7, 45);
        bool heldBoth = b2Reminders.Pending.Count == 0;
        b2Session = false;
        b2Reminders.Refresh();
        IReadOnlyList<TaskReminderEntry> afterSession = b2Reminders.Pending;
        Check("r5b2/session: during a focus session (Wait until the session ends) goal reminders are held like task ones; after it both ring",
            heldBoth && afterSession.Any(entry => entry.TaskId == b2Task) && afterSession.Any(entry => entry.TaskId == water), $"{heldBoth} {afterSession.Count}");
        Check("r5b2/tasks: task reminders are unchanged: the task's reminder comes first, keeps its key form, and the task-only Entries list has no goal",
            afterSession.Count >= 2 && afterSession[0].TaskId == b2Task && afterSession[0].Origin == TaskReminderOrigin.Task
            && !afterSession[0].Key.StartsWith("Goal", StringComparison.Ordinal) && afterSession[1].Key.StartsWith("Goal:", StringComparison.Ordinal)
            && b2Reminders.Entries.All(entry => entry.Origin == TaskReminderOrigin.Task) && b2Reminders.Entries.Any(entry => entry.TaskId == b2Task));
        bool startRefused = !await b2Reminders.StartAsync(afterSession.First(entry => entry.TaskId == water));
        Check("r5b2/tasks: a goal reminder never moves a task (Start session refuses it; no task got its id)",
            startRefused && b2Tasks.Lists.Tasks.All(item => item.Id != water));
        Check("r5b2/export: the Google Calendar export reads only the task list: no goal store, goal service or reminder source in it",
            typeof(TaskCalendarExportService).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .All(field => !field.FieldType.FullName!.Contains(".Goals.", StringComparison.Ordinal) && !field.FieldType.FullName!.Contains(".Reminders.", StringComparison.Ordinal)
                    && field.FieldType != typeof(TaskReminderService)));

        // The marks live in the goals store (device-local state) and come back after a restart.
        var b2Again = new GS.GoalStore(b2Docs, b2Protector, b2Clock);
        GS.GoalsMigration.RunBlocking(b2Db, b2Again, b2Clock, b2Dir);
        Check("r5b2/state: goal reminder marks are kept in 'goals.reminderState' (ids and times only; state, never synced) and read back after a restart",
            b2Again.ReminderState.Marks.Count >= 3
            && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.StateKeys.Contains(GS.GoalStore.ReminderStateKey)
            && !(await b2Docs.LoadAsync<JsonElement?>(GS.GoalStore.ReminderStateKey)).ToString()!.Contains("Water", StringComparison.Ordinal));

        // ---- The weekly goals review ----
        b2Clock.Now = B2At(b2Today, 10, 0);
        var b2Tidy = new TaskTidyUpService(b2Tasks, b2Actions, b2TaskSettings, b2Sessions, b2Docs, b2Clock);
        b2Tidy.LoadBlocking();
        b2Tidy.FollowsReviewOn = () => b2Store.PageSettings is { ReviewSettings.TidyUpAfter: true } settings ? settings.ReviewDay : null;
        var b2Review = new GS.GoalReviewService(b2Goals, b2Data, b2Clock, () => b2Session) { TidyUp = b2Tidy };
        // R6b3: the phone's review due rule against this service (GoalReviewService.DueAt / WeekOf / WeekText) on this PC's zone; a
        // parity fixture for android/checks (goals-ui/review-due.json). Settings and clock are put back afterwards.
        {
            GS.GoalPageSettings r6KeepSettings = b2Store.PageSettings;
            DateTimeOffset r6KeepNow = b2Clock.Now;
            string r6Iana = TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out string? converted) ? converted! : TimeZoneInfo.Local.Id;
            var r6Cases = new System.Text.Json.Nodes.JsonArray();
            DateTimeOffset R6Local(int y, int mo, int d, int h, int mi)
            {
                var local = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
                return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            }

            async Task R6Case(string name, DayOfWeek? day, TimeOnly time, G.GoalWeekStart weekStart, DateTimeOffset now)
            {
                await b2Goals.SetPageSettingsAsync(r6KeepSettings with { WeekStart = weekStart, Review = new GS.GoalReviewSettings(day, time, 1, false) });
                b2Clock.Now = now;
                DateTimeOffset due = b2Review.DueAt(now);
                DateOnly reviewed = b2Review.WeekOf(due);
                r6Cases.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["name"] = name,
                    ["input"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["zoneId"] = r6Iana, ["now"] = now.ToString("O"), ["day"] = day?.ToString(), ["time"] = time.ToString("HH:mm:ss"), ["weekStart"] = weekStart.ToString(),
                    },
                    ["expected"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["due"] = due.ToString("O"), ["week"] = reviewed.ToString("yyyy-MM-dd"), ["weekText"] = GS.GoalReviewService.WeekText(reviewed),
                    },
                });
            }

            await R6Case("Thu 8:00 AM, after it", DayOfWeek.Thursday, new TimeOnly(8, 0), G.GoalWeekStart.Sunday, R6Local(2026, 11, 12, 10, 0));
            await R6Case("Thu 8:00 AM, a minute before: last week's", DayOfWeek.Thursday, new TimeOnly(8, 0), G.GoalWeekStart.Sunday, R6Local(2026, 11, 12, 7, 59));
            await R6Case("no day: the week's first (Monday) at 6:00 PM, exactly then", null, new TimeOnly(18, 0), G.GoalWeekStart.Monday, R6Local(2026, 11, 16, 18, 0));
            await R6Case("no day, Monday, a minute before", null, new TimeOnly(18, 0), G.GoalWeekStart.Monday, R6Local(2026, 11, 16, 17, 59));
            await R6Case("Saturday start, Saturday 9:00 AM", DayOfWeek.Saturday, new TimeOnly(9, 0), G.GoalWeekStart.Saturday, R6Local(2026, 11, 15, 12, 0));
            await R6Case("no day, Sunday start, Sunday evening", null, new TimeOnly(18, 0), G.GoalWeekStart.Sunday, R6Local(2026, 11, 15, 20, 0));
            await R6Case("a week across two months", DayOfWeek.Tuesday, new TimeOnly(18, 0), G.GoalWeekStart.Sunday, R6Local(2026, 12, 2, 9, 0));
            await R6Case("2:30 AM on the spring-forward Sunday", DayOfWeek.Sunday, new TimeOnly(2, 30), G.GoalWeekStart.Sunday, R6Local(2027, 3, 14, 4, 0));
            await R6Case("Sunday start, review Wednesday", DayOfWeek.Wednesday, new TimeOnly(21, 15), G.GoalWeekStart.Sunday, R6Local(2026, 11, 14, 8, 0));

            string r6Folder = Path.Combine(DataDirGuard.Directory, "fixtures", "goals-ui");
            Directory.CreateDirectory(r6Folder);
            var r6File = new System.Text.Json.Nodes.JsonObject { ["area"] = "goals-ui", ["name"] = "review-due", ["source"] = "GoalReviewService.DueAt / WeekOf / WeekText (App)", ["cases"] = r6Cases };
            File.WriteAllText(Path.Combine(r6Folder, "review-due.json"), r6File.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            await b2Goals.SetPageSettingsAsync(r6KeepSettings);
            b2Clock.Now = r6KeepNow;
            Check("r6b3/fixture: the review due rule written for the phone's parity check (9 cases, zone " + r6Iana + ")", r6Cases.Count == 9);
        }

        await b2Goals.SetPageSettingsAsync(b2Store.PageSettings with { Review = new GS.GoalReviewSettings(DayOfWeek.Thursday, new TimeOnly(8, 0), 1, false) });
        DateOnly week = b2Review.WeekOf(b2Review.DueAt(b2Clock.Now));
        IReadOnlyList<G.Goal> asked = b2Review.GoalsToReview(b2Today);
        Check("r5b2/review: due at the review day and time (Thu 8:00 AM) for the week before it (Nov 8 – 14 here), asking every live goal not paused (Deep work too)",
            b2Review.DueAt(b2Clock.Now) == B2At(b2Today, 8) && week == new DateOnly(2026, 11, 8) && b2Review.Row().IsShown
            && asked.Count == 4 && asked.Any(goal => goal.IsDeepWork) && asked.All(goal => goal.Id != readGoal), $"{week} {asked.Count}");
        var reviewVm = new AccountabiliBuddy.App.ViewModels.GoalReviewViewModel(b2Review);
        Check("r5b2/review: the dialog says '1 of 4 · week of Nov 8 – 14 · ↑/↓ and Enter, or 1–4' and offers 1 Keep going, 2 Adjust, 3 Pause, 4 Decide next week",
            reviewVm.Sub == "1 of 4 · week of Nov 8 – 14 · ↑/↓ and Enter, or 1–4" && reviewVm.PositionText == "1 / 4"
            && reviewVm.Decisions.Select(decision => decision.Title).SequenceEqual(["Keep going", "Adjust the target", "Pause this goal", "Decide next week"]),
            reviewVm.Sub);
        G.Goal first = reviewVm.Shown!;
        await reviewVm.ChooseAsync(G.GoalReviewChoice.KeepGoing);
        G.Goal second = reviewVm.Shown!;
        bool closedOnStop = false;
        reviewVm.CloseRequested += (_, _) => closedOnStop = true;
        reviewVm.StopForNowCommand.Execute(null);
        reviewVm.Closed();
        var reopened = new AccountabiliBuddy.App.ViewModels.GoalReviewViewModel(b2Review);
        Check("r5b2/review: an answer is kept at once in the week's record; Stop for now keeps it and the review opens again at the next unanswered goal",
            closedOnStop && b2Review.RecordFor(week)?.Decisions.SingleOrDefault() is { Choice: G.GoalReviewChoice.KeepGoing } kept && kept.GoalId == first.Id
            && reopened.Shown?.Id == second.Id && reopened.Index == 1 && b2Review.Row().IsShown);

        // Deep work can't be paused from the review.
        int deepIndex = asked.ToList().FindIndex(goal => goal.IsDeepWork);
        reopened.Index = deepIndex;
        bool pauseOff = !reopened.Decisions.First(decision => decision.Choice == G.GoalReviewChoice.Pause).IsAvailable;
        GS.GoalChangeResult refused = await b2Review.DecideAsync(week, G.Goal.DeepWorkId, G.GoalReviewChoice.Pause);
        Check("r5b2/review: 'Pause this goal' is refused for Deep work (off in the dialog, refused by the service, nothing recorded, not paused)",
            pauseOff && refused == GS.GoalChangeResult.NotAllowed
            && b2Review.RecordFor(week)!.Decisions.All(decision => !(decision.GoalId == G.Goal.DeepWorkId && decision.Choice == G.GoalReviewChoice.Pause))
            && !b2Goals.Lists.Goals.First(goal => goal.IsDeepWork).IsPausedOn(b2Today));

        // Adjust opens Edit goal › Target pre-filled (the app's hook receives the goal and the suggestion; the editor takes the numbers).
        (Guid Goal, G.GoalReviewAdjustment? Suggested)? adjustAsked = null;
        reopened.AdjustTarget = (goalId, suggested) =>
        {
            adjustAsked = (goalId, suggested);
            return Task.CompletedTask;
        };
        reopened.Index = asked.ToList().FindIndex(goal => goal.Id == stretch);
        await reopened.ChooseAsync(G.GoalReviewChoice.Adjust);
        var b2Lookups = new AccountabiliBuddy.App.ViewModels.GoalEditorLookups([], [], false, [], false);
        var spanishLike = new G.Goal(Guid.NewGuid(), GS.GoalDefaults.WorkAreaId, "Spanish", "school", "#AA3377", G.GoalKind.Time,
            new G.GoalTarget(G.GoalPeriod.Day, 15, G.GoalUnit.Minutes, TargetAmount: 3000, TargetDate: new DateOnly(2027, 1, 31)), [B2Hand()], B2At(b2Today.AddDays(-60), 9), 9, b2Clock.Now);
        await b2Goals.AddGoalAsync(spanishLike);
        var adjustEditor = new AccountabiliBuddy.App.ViewModels.GoalEditorViewModel(b2Goals, b2Data, b2Lookups, b2Goals.Lists.Goals.First(goal => goal.Id == spanishLike.Id),
            AccountabiliBuddy.App.ViewModels.GoalEditSection.Target, b2Today, TimeZoneInfo.Local, false);
        adjustEditor.Target.ApplySuggestion(new G.GoalReviewAdjustment(new DateOnly(2027, 3, 3), 10, null));
        Check("r5b2/review: Adjust the target is recorded and opens Edit goal › Target with the suggested numbers pre-filled (date and amount)",
            adjustAsked?.Goal == stretch && b2Review.RecordFor(week)!.Decisions.Any(decision => decision.GoalId == stretch && decision.Choice == G.GoalReviewChoice.Adjust)
            && adjustEditor.Section == AccountabiliBuddy.App.ViewModels.GoalEditSection.Target
            && adjustEditor.Target.TargetDate == new DateTime(2027, 3, 3) && adjustEditor.Target.Amount == 10);
        await b2Goals.DeleteGoalAsync(spanishLike.Id);

        // Snooze: AB asks again after the snooze; PB's snooze stays (a quiet row that can still start it).
        await b2Review.SnoozeAsync();
        bool abHidden = !b2Review.Row().IsShown;
        bool abAtNine = b2Review.RecordFor(week)!.SnoozedUntil == B2At(b2Today.AddDays(1), 9, 0);
        b2Clock.Now = B2At(b2Today.AddDays(1), 10, 5);
        bool abBack = b2Review.Row().IsShown;
        b2Pb = true;
        await b2Review.SnoozeAsync();
        GS.GoalReviewRow pbRow = b2Review.Row();
        b2Clock.Now = B2At(b2Today.AddDays(5), 9, 0);
        GS.GoalReviewRow pbLater = b2Review.Row();
        bool pbAtNine = b2Review.RecordFor(week)!.SnoozedUntil is DateTimeOffset pbUntil && pbUntil.Hour == 9 && pbUntil.Minute == 0 && pbUntil > B2At(b2Today.AddDays(2), 0);
        b2Pb = false;
        Check("r5b2/review: snooze: AccountabiliBuddy hides the row for 1 day and then asks again; ProductaBuddy keeps it snoozed for the week (a quiet row, no Snooze, still startable)",
            abHidden && abAtNine && pbAtNine && abBack && pbRow is { IsShown: true, IsSnoozed: true, CanSnooze: false } && pbLater is { IsSnoozed: true, IsShown: true }, $"{abHidden} {abBack} {pbRow} {pbLater}");

        // Never during a session (the snooze taken off first, as if the user started it from the quiet row).
        await b2Goals.SaveReviewAsync(b2Review.RecordFor(week)! with { SnoozedUntil = null });
        b2Clock.Now = B2At(b2Today.AddDays(1), 11, 0);
        var sessionVm = new AccountabiliBuddy.App.ViewModels.GoalReviewViewModel(b2Review);
        bool closedBySession = false;
        sessionVm.CloseRequested += (_, _) => closedBySession = true;
        b2Session = true;
        b2Review.NotifyChanged();
        GS.GoalChangeResult inSession = await b2Review.DecideAsync(week, water, G.GoalReviewChoice.KeepGoing);
        bool hiddenInSession = !b2Review.Row().IsShown;
        b2Session = false;
        sessionVm.Closed();
        Check("r5b2/review: never during a focus session: the row hides, an open review closes (answers kept) and no answer is taken",
            closedBySession && inSession == GS.GoalChangeResult.NotAllowed && hiddenInSession && b2Review.RecordFor(week)!.Decisions.Count == 2);

        // Run the tidy-up straight after: the Shelf's card hides, the review leads into it, and the row stays while it is due.
        b2Clock.Now = B2At(b2Today.AddDays(-35), 9);
        await b2Actions.AddAsync(Guid.Parse("bbbbbbbb-0000-0000-0000-000000005202"), "old idea", TaskBin.Later, null, null, null);
        await Task.Delay(150);
        b2Clock.Now = B2At(b2Today, 10, 30);
        await b2Goals.SetPageSettingsAsync(b2Store.PageSettings with { Review = new GS.GoalReviewSettings(DayOfWeek.Thursday, new TimeOnly(8, 0), 1, true) });
        bool cardHidden = b2Tidy.Card() is null && b2Review.TidyUpDue;
        var tidyVm = new AccountabiliBuddy.App.ViewModels.GoalReviewViewModel(b2Review);
        bool tidyNote = tidyVm.ShowsTidyUpNote && tidyVm.TidyUpNote == "Then the tidy-up · about 2 minutes";
        bool tidyClosed = false;
        tidyVm.CloseRequested += (_, _) => tidyClosed = true;
        for (int guard = 0; guard < 6 && !tidyClosed && !tidyVm.IsFinished; guard++)
        {
            await tidyVm.ChooseAsync(guard == 0 ? G.GoalReviewChoice.DecideNextWeek : G.GoalReviewChoice.KeepGoing);
        }

        tidyVm.Closed();
        bool complete = GS.GoalReviewService.IsComplete(b2Review.RecordFor(week), b2Review.GoalsToReview(b2Today));
        GS.GoalReviewRow tidyRow = b2Review.Row();
        bool planStarts = b2Tidy.Start() is not null;
        b2Tidy.Stop();
        Check("r5b2/tidy: with 'Run the tidy-up straight after' on, the Shelf's card is hidden, the review shows 'Then the tidy-up', and its last answer leads into the tidy-up",
            cardHidden && tidyNote && tidyClosed && tidyVm.ThenTidyUp && complete && planStarts, $"{cardHidden} {tidyNote} {tidyClosed} {tidyVm.ThenTidyUp} {complete} {planStarts}");
        Check("r5b2/tidy: the tidy-up stays reachable through the review: with every goal answered the row stays while the tidy-up is due ('The tidy-up is next')",
            tidyRow is { IsShown: true, Note: "The tidy-up is next · about 2 minutes" } && b2Review.RecordFor(week)!.Decisions.Any(decision => decision.Choice == G.GoalReviewChoice.DecideNextWeek),
            tidyRow.ToString());
        await b2Tidy.DismissAsync();
        Check("r5b2/tidy: once the tidy-up is handled for the week and every goal answered, the row goes until next week", !b2Review.Row().IsShown);

        Check("r5b2/private: goal names and reasons aren't in any log file of the data folder",
            Directory.GetFiles(b2Dir, "*.log", SearchOption.AllDirectories).All(file =>
            {
                string text = File.ReadAllText(file);
                return !text.Contains("Floss", StringComparison.Ordinal) && !text.Contains("if not done yet", StringComparison.Ordinal);
            }));

        b2Reminders.Dispose();
        b2Review.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(b2Dir, true); } catch (IOException) { }
    }
}
