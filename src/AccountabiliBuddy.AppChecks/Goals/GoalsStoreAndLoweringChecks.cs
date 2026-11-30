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

/// <summary>Round 2 R4 T2: goals store, Deep work migration and lowering rules (own temp databases).</summary>
internal static class GoalsStoreAndLoweringChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var store = w.Store;
        var sessions = w.Sessions;
        var wait = w.Wait;
        var service = w.Service;
        var gProtector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string NewGoalsDir() => DataDirGuard.NewFolder("goals");
        string gDir = NewGoalsDir();
        var gClock = new Clock(new DateTimeOffset(2026, 11, 11, 10, 0, 0, TimeSpan.FromHours(-8)));
        var gDb = new LocalDatabase(gDir);
        var gDocs = new SqliteJsonDocumentStore(gDb, gClock);
        var gConfig = new ConfigurationService(new SqliteProfileStore(gDb, gClock), gDocs, gClock);
        var gEngine = new SessionEngine(gClock);
        var gSessions = new SessionController(gEngine, gConfig, gClock);
        var gDaily = new GoalService(gDocs);
        gDaily.LoadBlocking();
        bool gPb = false;
        bool gWorkLeft = false;
        TimeSpan gWait = TimeSpan.FromMinutes(10);
        async Task Settle() => await Task.Delay(150);
        DateOnly gToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(gClock.Now, TimeZoneInfo.Local).DateTime);

        // First run: exactly Work + Deep work, behind a backup and the marker.
        var gStore1 = new GS.GoalStore(gDocs, gProtector, gClock);
        GS.GoalModelState first = GS.GoalsMigration.RunBlocking(gDb, gStore1, gClock, gDir);
        G.Goal? dwRecord = gStore1.Lists.DeepWorkRecord;
        Check("r4t2/migration: the first run makes exactly the Work area and the built-in Deep work goal in it, nothing else",
            first == GS.GoalModelState.Ready
            && gStore1.Lists.Areas.Count == 1 && gStore1.Lists.Areas[0] is { Id: var workId, Name: "Work", IsLive: true } && workId == GS.GoalDefaults.WorkAreaId
            && gStore1.Lists.Goals.Count == 1 && dwRecord is { Name: "Deep work", BuiltIn: true, Kind: G.GoalKind.Time } && dwRecord.AreaId == GS.GoalDefaults.WorkAreaId
            && dwRecord.Sources.Count == 1 && dwRecord.Sources[0].Type == G.GoalSourceType.FocusAll && dwRecord.Pauses is null
            && gStore1.Lists.Entries.Count == 0 && gStore1.Lists.Reminders.Count == 0 && gStore1.Lists.Reviews.Count == 0);
        Check("r4t2/migration: a database backup is written first ('goals'), the marker last; the log holds counts, never names",
            Directory.GetFiles(gDb.BackupFolder).Any(file => Path.GetFileName(file).Contains("goals", StringComparison.Ordinal))
            && (await gDocs.LoadAsync<JsonElement?>(GS.GoalStore.MarkerKey)) is not null
            && File.ReadAllText(Path.Combine(gDir, GS.GoalsMigration.LogFileName)) is var firstLog
            && firstLog.Contains("goals made", StringComparison.Ordinal) && !firstLog.Contains("Deep work", StringComparison.Ordinal)
            && !firstLog.Contains("Work\"", StringComparison.Ordinal));
        Check("r4t2/migration: Deep work has no weekly target by default; the 'goal' document is untouched (60)",
            gStore1.DeepWork == GS.DeepWorkGoalSettings.Default && gDaily.Current.DailyMinutes == 60
            && (await gDocs.LoadAsync<JsonElement?>("goal")) is null);
        int backupsAfterFirst = Directory.GetFiles(gDb.BackupFolder).Length;

        var gStore = new GS.GoalStore(gDocs, gProtector, gClock);
        GS.GoalModelState second = GS.GoalsMigration.RunBlocking(gDb, gStore, gClock, gDir);
        string secondLog = File.ReadAllText(Path.Combine(gDir, GS.GoalsMigration.LogFileName));
        Check("r4t2/migration: a second start takes the load path (same two items, no new backup, nothing made again)",
            second == GS.GoalModelState.Ready && gStore.Lists.Areas.Count == 1 && gStore.Lists.Goals.Count == 1
            && Directory.GetFiles(gDb.BackupFolder).Length == backupsAfterFirst
            && secondLog.Split("goals made").Length == 2 && secondLog.Split("backup written").Length == 2);
        Check("r4t2/migration: Seed on its own output adds nothing (idempotent) and stays balanced",
            GS.GoalsMigration.Seed(gStore.Lists, gClock.Now) is var reseeded && reseeded.Goals.Count == 1 && reseeded.Areas.Count == 1
            && GS.GoalsMigration.IsBalanced(gStore.Lists, reseeded));

        var goals = new GS.GoalsService(gStore, gDaily, gSessions, gClock, () => gPb, () => gWorkLeft, () => gWait);
        Check("r4t2/deepwork: the daily target is a view over the 'goal' document (GoalService)",
            goals.DeepWork is { Target.Amount: 60.0, Target.Period: G.GoalPeriod.Day, SecondTarget: null });

        // Sealed at rest: no goal name, note or reason in plain text in any stored document.
        Guid spanishId = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000001");
        var spanish = new G.Goal(spanishId, GS.GoalDefaults.WorkAreaId, "Spanish practice", "school", "#AA3377", G.GoalKind.Time,
            new G.GoalTarget(G.GoalPeriod.Day, 30, G.GoalUnit.Minutes), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)],
            gClock.Now, 1, gClock.Now, Notes: "very private note");
        GS.GoalChangeResult added = await goals.AddGoalAsync(spanish);
        await goals.SaveAreaAsync(new G.GoalArea(Guid.NewGuid(), "Secret hobbies", "palette", "#112233", 1, gClock.Now));
        await goals.SaveReminderAsync(new G.GoalReminder(Guid.NewGuid(), spanishId, G.GoalReminderDays.EveryDay, new TimeOnly(9, 0), 0, gClock.Now, Reason: "private reason"));
        await goals.SaveReviewAsync(new G.GoalReviewRecord(Guid.NewGuid(), gToday, [], 0, gClock.Now, Notes: "review secret"));
        var rawDocs = new List<string>();
        foreach (string key in GS.GoalStore.SealedKeys)
        {
            rawDocs.Add((await gDocs.LoadAsync<JsonElement>(key)).GetRawText());
        }

        string allRaw = string.Join("\n", rawDocs);
        Check("r4t2/sealed: the five goal lists are sealed (one 'data' blob each): no goal, area, note, reason or Deep work name in plain text",
            added == GS.GoalChangeResult.Applied && rawDocs.All(raw => raw.StartsWith("{\"data\":", StringComparison.Ordinal))
            && !allRaw.Contains("Spanish", StringComparison.Ordinal) && !allRaw.Contains("Secret hobbies", StringComparison.Ordinal)
            && !allRaw.Contains("very private", StringComparison.Ordinal) && !allRaw.Contains("private reason", StringComparison.Ordinal)
            && !allRaw.Contains("review secret", StringComparison.Ordinal) && !allRaw.Contains("Deep work", StringComparison.Ordinal),
            allRaw.Length > 300 ? allRaw[..300] : allRaw);
        var reread = new GS.GoalStore(gDocs, gProtector, gClock);
        Check("r4t2/sealed: they read back whole on this PC (goal, area, reminder, review)",
            reread.LoadBlocking() && reread.Lists.Goals.Any(goal => goal is { Name: "Spanish practice", Notes: "very private note" })
            && reread.Lists.Areas.Count == 2 && reread.Lists.Reminders.Single().Reason == "private reason" && reread.Lists.Reviews.Single().Notes == "review secret");

        // Weekly target: adding and raising at once; lowering waits, refused in a session, applies after the delay.
        Check("r4t2/weekly: adding a weekly target applies at once", await goals.SetDeepWorkWeeklyAsync(600) == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings.WeeklyMinutes == 600 && goals.DeepWork is { SecondTarget: { Amount: 600.0, Period: G.GoalPeriod.Week } });
        Check("r4t2/weekly: raising applies at once", await goals.SetDeepWorkWeeklyAsync(900) == GS.GoalChangeResult.Applied && goals.DeepWorkSettings.WeeklyMinutes == 900);
        DateTimeOffset lowerAt = gClock.Now;
        Check("r4t2/weekly: lowering (AccountabiliBuddy mode, no session) waits the looser-change delay; the target stays",
            await goals.SetDeepWorkWeeklyAsync(300) == GS.GoalChangeResult.Waiting && goals.DeepWorkSettings.WeeklyMinutes == 900
            && goals.DeepWorkSettings.PendingWeekly is { Amount: 300.0 } pendingWeekly && pendingWeekly.AppliesAt == lowerAt + gWait
            && goals.DeepWork is { SecondTarget.PendingChange.Amount: 300.0 });
        gClock.Now += TimeSpan.FromMinutes(3);
        Check("r4t2/weekly: asking again for the same lower value keeps the wait's time",
            await goals.SetDeepWorkWeeklyAsync(300) == GS.GoalChangeResult.Waiting && goals.DeepWorkSettings.PendingWeekly!.AppliesAt == lowerAt + gWait);
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/weekly: before the delay ends nothing changes", goals.DeepWorkSettings.WeeklyMinutes == 900);
        gClock.Now += TimeSpan.FromMinutes(8);
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/weekly: after the delay, no session: the lower target applies", goals.DeepWorkSettings is { WeeklyMinutes: 300, PendingWeekly: null });
        Check("r4t2/weekly: a waiting change survives a restart (kept in 'goals.deepWork')",
            await goals.SetDeepWorkWeeklyAsync(240) == GS.GoalChangeResult.Waiting
            && new GS.GoalStore(gDocs, gProtector, gClock) is var restarted && restarted.LoadBlocking() && restarted.DeepWork.PendingWeekly is { Amount: 240.0 });
        await goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);
        Check("r4t2/weekly: Cancel drops the waiting change; the target stays", goals.DeepWorkSettings is { WeeklyMinutes: 300, PendingWeekly: null });
        await goals.SetDeepWorkWeeklyAsync(200);
        Check("r4t2/weekly: raising drops a waiting lower value", await goals.SetDeepWorkWeeklyAsync(360) == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings is { WeeklyMinutes: 360, PendingWeekly: null });

        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        Check("r4t2/weekly: during a session, lowering is refused (AccountabiliBuddy mode)",
            await goals.SetDeepWorkWeeklyAsync(120) == GS.GoalChangeResult.RefusedDuringSession && goals.DeepWorkSettings is { WeeklyMinutes: 360, PendingWeekly: null });
        Check("r4t2/weekly: during a session, raising still applies at once", await goals.SetDeepWorkWeeklyAsync(420) == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings.WeeklyMinutes == 420);
        gEngine.EndSession();
        await goals.SetDeepWorkWeeklyAsync(300);
        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        bool heldInSession = goals.DeepWorkSettings is { WeeklyMinutes: 420, PendingWeekly: not null };
        gEngine.EndSession();
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/weekly: a waiting lower value never applies during a session; it does once the session ended",
            heldInSession && goals.DeepWorkSettings is { WeeklyMinutes: 300, PendingWeekly: null });
        gWorkLeft = true;
        await goals.SetDeepWorkWeeklyAsync(250);
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        bool heldByWorkHours = goals.DeepWorkSettings.WeeklyMinutes == 300;
        gWorkLeft = false;
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/weekly: the existing work-hours rule holds a waiting lower value too (Q362)", heldByWorkHours && goals.DeepWorkSettings.WeeklyMinutes == 250);
        Check("r4t2/weekly: removing the weekly target is a lowering (waits)", await goals.SetDeepWorkWeeklyAsync(null) == GS.GoalChangeResult.Waiting
            && goals.DeepWorkSettings is { WeeklyMinutes: 250, PendingWeekly: { Amount: null } });
        await goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);

        // ProductaBuddy mode (Q362): no delay and no session rule, the work-hours rule kept.
        gPb = true;
        await goals.ModeChangedAsync();
        Check("r4t2/pb: lowering applies at once when the work-hours rule is clear", await goals.SetDeepWorkWeeklyAsync(200) == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings.WeeklyMinutes == 200);
        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        Check("r4t2/pb: lowering applies at once even during a session", await goals.SetDeepWorkWeeklyAsync(180) == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings.WeeklyMinutes == 180);
        gEngine.EndSession();
        gWorkLeft = true;
        DateTimeOffset pbAt = gClock.Now;
        Check("r4t2/pb: with work left today it waits (applies at once once the rule clears, no delay)",
            await goals.SetDeepWorkWeeklyAsync(150) == GS.GoalChangeResult.Waiting && goals.DeepWorkSettings.PendingWeekly!.AppliesAt == pbAt);
        await goals.ApplyPendingIfReadyAsync();
        bool pbHeld = goals.DeepWorkSettings.WeeklyMinutes == 180;
        gWorkLeft = false;
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/pb: held while work is left; applies as soon as it isn't", pbHeld && goals.DeepWorkSettings is { WeeklyMinutes: 150, PendingWeekly: null });
        gWorkLeft = true;
        await goals.SetDeepWorkWeeklyAsync(120);
        gPb = false;
        await goals.ModeChangedAsync();
        Check("r4t2/pb: switching to AccountabiliBuddy mode restarts a waiting change's full delay",
            goals.DeepWorkSettings.PendingWeekly is { Amount: 120.0 } restartedWait && restartedWait.AppliesAt == gClock.Now + gWait);
        gWorkLeft = false;
        await goals.ApplyPendingIfReadyAsync();
        bool notEarly = goals.DeepWorkSettings.WeeklyMinutes == 150;
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/pb: ...and it applies only after that delay", notEarly && goals.DeepWorkSettings.WeeklyMinutes == 120);

        // Daily target: through GoalService, the same rule.
        Check("r4t2/daily: raising applies at once through GoalService (the 'goal' document)",
            await goals.SetDeepWorkDailyAsync(90) == GS.GoalChangeResult.Applied && gDaily.Current.DailyMinutes == 90
            && (await gDocs.LoadAsync<GoalSettings>("goal"))?.DailyMinutes == 90 && goals.DeepWork is { Target.Amount: 90.0 });
        Check("r4t2/daily: lowering waits (AccountabiliBuddy mode); GoalService keeps 90 meanwhile",
            await goals.SetDeepWorkDailyAsync(45) == GS.GoalChangeResult.Waiting && gDaily.Current.DailyMinutes == 90
            && goals.DeepWork is { Target: { Amount: 90.0, PendingChange.Amount: 45.0 } });
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/daily: after the delay it applies through GoalService", gDaily.Current.DailyMinutes == 45
            && (await gDocs.LoadAsync<GoalSettings>("goal"))?.DailyMinutes == 45 && goals.DeepWorkSettings.PendingDaily is null);
        await goals.SetDeepWorkDailyAsync(30);
        await gDaily.SetAsync(60);
        await Settle();
        Check("r4t2/daily: a daily goal set elsewhere (goal card, another PC) drops a waiting lower value", goals.DeepWorkSettings.PendingDaily is null
            && gDaily.Current.DailyMinutes == 60);
        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        Check("r4t2/daily: lowering is refused during a session (AccountabiliBuddy mode)", await goals.SetDeepWorkDailyAsync(30) == GS.GoalChangeResult.RefusedDuringSession
            && gDaily.Current.DailyMinutes == 60);
        gEngine.EndSession();

        // Track time only: a lowering; the guards keep the 'goal' document's minutes.
        Check("r4t2/track: Track time only waits (AccountabiliBuddy mode)", await goals.SetTrackTimeOnlyAsync(true) == GS.GoalChangeResult.Waiting
            && goals.DeepWork is { Target: { Amount: 60.0, PendingChange.Amount: null } });
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        Check("r4t2/track: after the delay Deep work shows no targets; the 'goal' document keeps 60 for the guards",
            goals.DeepWorkSettings is { TrackTimeOnly: true, WeeklyMinutes: null } && goals.DeepWork is { Target.Amount: null, SecondTarget: null }
            && gDaily.Current.DailyMinutes == 60);
        Check("r4t2/track: turning it off is stricter (at once)", await goals.SetTrackTimeOnlyAsync(false) == GS.GoalChangeResult.Applied
            && goals.DeepWork is { Target.Amount: 60.0 });

        // Review fix 2: Deep work changes run one at a time: a raise asked for while a lowering applies is never lost.
        await goals.SetDeepWorkDailyAsync(90);
        await goals.SetDeepWorkDailyAsync(45);
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        Task applying = goals.ApplyPendingIfReadyAsync();
        Task<GS.GoalChangeResult> raisingDaily = goals.SetDeepWorkDailyAsync(120);
        Task<GS.GoalChangeResult> raisingWeekly = goals.SetDeepWorkWeeklyAsync(1000);
        await Task.WhenAll(applying, raisingDaily, raisingWeekly);
        Check("r4t2fix/race: a raise asked for while a lowering applies survives it (daily 120 after the waiting 45; the weekly raise kept)",
            gDaily.Current.DailyMinutes == 120 && raisingDaily.Result == GS.GoalChangeResult.Applied
            && goals.DeepWorkSettings is { WeeklyMinutes: 1000, PendingDaily: null, PendingWeekly: null },
            $"daily {gDaily.Current.DailyMinutes}, weekly {goals.DeepWorkSettings.WeeklyMinutes}");
        await gDaily.SetAsync(60);
        await Settle();

        // R4 milestone review fix 1: a raise through GoalService (the goal card, another PC) while the apply saves wins over the lowering.
        await goals.SetDeepWorkDailyAsync(90);
        await goals.SetDeepWorkDailyAsync(45);
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        Task applyingLower = goals.ApplyPendingIfReadyAsync();
        await gDaily.SetAsync(150);
        await applyingLower;
        Check("r4ms/race: a raise made through GoalService while a waiting lowering applies survives (the lowering is dropped)",
            gDaily.Current.DailyMinutes == 150 && (await gDocs.LoadAsync<GoalSettings>("goal"))?.DailyMinutes == 150 && goals.DeepWorkSettings.PendingDaily is null,
            $"daily {gDaily.Current.DailyMinutes}");
        await gDaily.SetAsync(60);
        await Settle();

        // R4 review fix: a lowering made in ProductaBuddy mode (held by the work-hours rule) seen after a restart in AccountabiliBuddy
        // mode (the switch this service never saw) waits the full delay first.
        gPb = true;
        gWorkLeft = true;
        bool pbWaits = await goals.SetDeepWorkDailyAsync(40) == GS.GoalChangeResult.Waiting && goals.DeepWorkSettings.PendingDaily is { MadeInProductaBuddy: true };
        gPb = false;
        gWorkLeft = false;
        var restartedGoals = new GS.GoalsService(gStore, gDaily, gSessions, gClock, () => false, () => false, () => gWait);
        await restartedGoals.ApplyPendingIfReadyAsync();
        bool heldAfterRestart = gDaily.Current.DailyMinutes == 60 && restartedGoals.DeepWorkSettings.PendingDaily is { MadeInProductaBuddy: false } held
            && held.AppliesAt == gClock.Now + gWait;
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await restartedGoals.ApplyPendingIfReadyAsync();
        Check("r4fix/pb: a PB-made lowering seen in AB mode after a restart waits the full delay, then applies",
            pbWaits && heldAfterRestart && gDaily.Current.DailyMinutes == 40 && restartedGoals.DeepWorkSettings.PendingDaily is null,
            $"{pbWaits} {heldAfterRestart} {gDaily.Current.DailyMinutes}");
        await gDaily.SetAsync(60);
        await Settle();

        // Deep work's protections; other goals at once.
        G.Goal dw = goals.DeepWork!;
        Check("r4t2/deepwork: can't be paused or deleted",
            await goals.PauseGoalAsync(G.Goal.DeepWorkId) == GS.GoalChangeResult.NotAllowed && await goals.DeleteGoalAsync(G.Goal.DeepWorkId) == GS.GoalChangeResult.NotAllowed
            && goals.Lists.DeepWorkRecord is { Pauses: null, DeletedAt: null });
        Check("r4t2/deepwork: its sources stay focus only (a hand source is refused; no hand entries)",
            await goals.UpdateGoalAsync(dw with { Sources = [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)] }) == GS.GoalChangeResult.NotAllowed
            && await goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), G.Goal.DeepWorkId, gToday, null, 30, G.GoalEntrySource.Hand, gClock.Now)) == GS.GoalChangeResult.NotAllowed
            && goals.Lists.Entries.All(entry => entry.GoalId != G.Goal.DeepWorkId));
        Check("r4t2/deepwork: its name can change; the target in the edit is ignored (targets go through the Deep work rule)",
            await goals.UpdateGoalAsync(dw with { Name = "Focus time", Target = dw.Target with { Amount = 5 } }) == GS.GoalChangeResult.Applied
            && goals.DeepWork is { Name: "Focus time", Target.Amount: 60.0, BuiltIn: true } && gDaily.Current.DailyMinutes == 60);
        Check("r4t2/deepwork: a store change can't take Deep work away (it stays built in, live, focus only)",
            await gStore.ChangeAsync(null, (lists, now) => lists with { Goals = lists.Goals.Where(goal => goal.Id != G.Goal.DeepWorkId).ToList() }) is var _
            && goals.Lists.DeepWorkRecord is { BuiltIn: true, Name: "Focus time" });
        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        G.Goal storedSpanish = goals.Lists.Goals.Single(goal => goal.Id == spanishId);
        Check("r4t2/other: lowering another goal applies at once, even during a session",
            await goals.UpdateGoalAsync(storedSpanish with { Target = storedSpanish.Target with { Amount = 10 } }) == GS.GoalChangeResult.Applied
            && goals.Lists.Goals.Single(goal => goal.Id == spanishId).Target is { Amount: 10.0, PendingChange: null });
        gEngine.EndSession();
        Check("r4t2/other: pausing applies at once; resuming the same day leaves no stretch",
            await goals.PauseGoalAsync(spanishId) == GS.GoalChangeResult.Applied && goals.Lists.Goals.Single(goal => goal.Id == spanishId).IsPausedOn(gToday)
            && await goals.ResumeGoalAsync(spanishId) == GS.GoalChangeResult.Applied && goals.Lists.Goals.Single(goal => goal.Id == spanishId).Pauses is null);
        Check("r4t2/other: a 'Coming soon' source (weight) is refused, and since GS5a a task carries this goal is taken",
            await goals.AddGoalAsync(spanish with { Id = Guid.NewGuid(), Sources = [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthWeight)] }) == GS.GoalChangeResult.NotAllowed
            && await goals.AddGoalAsync(spanish with { Id = Guid.NewGuid(), Sources = [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.GoalField)] }) == GS.GoalChangeResult.Applied);

        // Guard safety: hand entries on goals never change the guards' focus totals or the goal unlock.
        var gDeepWork = new DeepWorkService(gSessions, gDaily, () => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => false);
        await gDeepWork.ReloadAsync();
        var beforeProgress = gDeepWork.Progress;
        var beforeUnlock = gDeepWork.UnlockProgress;
        TimeSpan beforeCounted = gDeepWork.FocusedOn(gToday);
        await goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), spanishId, gToday, new TimeOnly(9, 0), 120, G.GoalEntrySource.Hand, gClock.Now));
        await goals.SaveEntryAsync(new G.GoalEntry(Guid.NewGuid(), spanishId, gToday.AddDays(-1), null, 240, G.GoalEntrySource.Hand, gClock.Now));
        await gDeepWork.ReloadAsync();
        Check("r4t2/guard: hand time and entries on goals leave the guard's focus total, Deep work's progress and the goal unlock as they were",
            goals.Lists.Entries.Count(entry => entry.IsLive) == 2 && gDeepWork.Progress == beforeProgress && gDeepWork.UnlockProgress == beforeUnlock
            && gDeepWork.FocusedOn(gToday) == beforeCounted && gDeepWork.FocusedOn(gToday) == TimeSpan.Zero);
        // R4 review fix: the real DeepWorkService with hand time in it (a session added by hand in History on this PC and one
        // added by hand on another device): the guard's counted focus and the goal unlock stay what the sessions the user ran give.
        DateTimeOffset gNow = gClock.Now;
        IReadOnlyList<SessionRecord> ranOnly = [];
        IReadOnlyList<SessionRecord> withAdded = [new SessionRecord(gNow.AddHours(-3), SessionMode.Added, null, gNow.AddHours(-2), SessionEventKind.Ended, null)];
        IReadOnlyList<AccountabiliBuddy.Core.Sync.SyncSession> othersRan = [new AccountabiliBuddy.Core.Sync.SyncSession(gNow.AddMinutes(-50), gNow.AddMinutes(-40), "Work", false)];
        IReadOnlyList<AccountabiliBuddy.Core.Sync.SyncSession> othersWithAdded =
            [.. othersRan, new AccountabiliBuddy.Core.Sync.SyncSession(gNow.AddMinutes(-90), gNow.AddMinutes(-60), null, true)];
        var dwRan = new DeepWorkService(gSessions, gDaily, () => Task.FromResult(ranOnly), () => othersRan, _ => false);
        var dwHand = new DeepWorkService(gSessions, gDaily, () => Task.FromResult(withAdded), () => othersWithAdded, _ => false);
        await dwRan.ReloadAsync();
        await dwHand.ReloadAsync();
        Check("r4fix/guard: hand-added sessions (this PC's and another device's) leave the guard's counted focus and the goal unlock as the sessions run give (10 min)",
            dwHand.FocusedOn(gToday) == dwRan.FocusedOn(gToday) && dwHand.FocusedOn(gToday) == TimeSpan.FromMinutes(10)
            && dwHand.UnlockProgress == dwRan.UnlockProgress && dwHand.UnlockProgress.Focused == TimeSpan.FromMinutes(10),
            $"{dwHand.FocusedOn(gToday)} {dwRan.FocusedOn(gToday)} {dwHand.UnlockProgress} {dwRan.UnlockProgress}");
        Check("r4fix/guard: ...while Deep work's shown progress counts them (60 + 30 + 10 = 100 min)",
            dwHand.Progress.Focused == TimeSpan.FromMinutes(100) && dwRan.Progress.Focused == TimeSpan.FromMinutes(10), $"{dwHand.Progress} {dwRan.Progress}");
        dwRan.Dispose();
        dwHand.Dispose();
        string appRoot = RepoPaths.Root + "/src/AccountabiliBuddy.App/Services/";
        string[] guardSources = ["DeepWorkService.cs", "WorkHoursGuard.cs", "UnlockService.cs", "LightsOutService.cs", "PreWorkService.cs", "WorkGateService.cs"];
        Check("r4t2/guard: the guards, the goal unlock and Deep work's counter never read the goals store, goal counts or entries",
            guardSources.All(file => File.ReadAllText(appRoot + file) is var text
                && !text.Contains("Services.Goals", StringComparison.Ordinal) && !text.Contains("GoalStore", StringComparison.Ordinal)
                && !text.Contains("GoalsService", StringComparison.Ordinal) && !text.Contains("GoalCounting", StringComparison.Ordinal)
                && !text.Contains("GoalEntry", StringComparison.Ordinal) && !text.Contains("Core.Goals", StringComparison.Ordinal)));

        // Registry and backups.
        IReadOnlyList<string> storedGoalKeys = (await gDocs.ListKeysAsync()).Where(key => key.StartsWith("goals.", StringComparison.Ordinal)).ToList();
        Check("r4t2/registry: every goals document is classified: the lists with the task lists, the page's settings device, marker and waiting changes state; none synced",
            AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.Unclassified(await gDocs.ListKeysAsync()).Count == 0
            && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.GoalKeys.SequenceEqual(GS.GoalStore.SealedKeys)
            && GS.GoalStore.SealedKeys.All(key => !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice(key))
            && new[] { "goals.deepWork", "goals.ui", "goals.settings" }.All(AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice)
            && new[] { "goals.model", "goals.modelAttempt", "goals.deepWork.pending" }.All(AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.StateKeys.Contains)
            && storedGoalKeys.All(key => !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.SyncedKeys.Contains(key)),
            string.Join(",", storedGoalKeys));
        var goalTypes = new HashSet<Type>();
        var seenR4 = new HashSet<Type>();
        void WalkR4(Type type)
        {
            if (!seenR4.Add(type) || type.Namespace is null || !type.Namespace.StartsWith("AccountabiliBuddy", StringComparison.Ordinal))
            {
                return;
            }

            if (type.Namespace.Contains("Goals", StringComparison.Ordinal))
            {
                goalTypes.Add(type);
            }

            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                WalkR4(property.PropertyType);
                foreach (Type argument in property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments() : [])
                {
                    WalkR4(argument);
                }
            }
        }

        // GS1a (ADR 79 Accepted): goal types reach the sync file only through its five goal parts.
        string[] goalParts = ["Goals", "GoalAreas", "GoalEntries", "GoalReminders", "GoalReviews"];
        seenR4.Add(typeof(SyncFile));
        foreach (PropertyInfo property in typeof(SyncFile).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => !goalParts.Contains(property.Name)))
        {
            WalkR4(property.PropertyType);
            foreach (Type argument in property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments() : [])
            {
                WalkR4(argument);
            }
        }

        Type[] partTypes = goalParts.Select(name => typeof(SyncFile).GetProperty(name)!.PropertyType.GetGenericArguments().Single()).ToArray();
        Check("r4t2/sync: goal types reach the sync file only through its five goal parts (ADR 79 Accepted, GS1a)",
            goalTypes.Count == 0 && seenR4.Count > 5
            && partTypes.SequenceEqual([typeof(G.Goal), typeof(G.GoalArea), typeof(G.GoalEntry), typeof(G.GoalReminder), typeof(G.GoalReviewRecord)]),
            string.Join(",", goalTypes.Select(type => type.Name)));
        Check("gs1a/seeds: Core's GoalSeeds make exactly the PC's first-run Work and Deep work (GoalDefaults), so the pristine-seed rule sees them",
            GS.GoalDefaults.NewWorkArea(gClock.GetUtcNow()) == G.GoalSeeds.WorkArea(gClock.GetUtcNow())
            && JsonSerializer.Serialize(GS.GoalDefaults.NewDeepWork(GS.GoalDefaults.WorkAreaId, gClock.GetUtcNow()), AccountabiliBuddy.Core.Sync.SyncJson.Options)
                == JsonSerializer.Serialize(G.GoalSeeds.DeepWork(gClock.GetUtcNow()), AccountabiliBuddy.Core.Sync.SyncJson.Options)
            && GS.GoalDefaults.WorkAreaId == G.GoalSeeds.WorkAreaId && GS.GoalDefaults.DeepWorkStoredTarget == G.GoalSeeds.DeepWorkStoredTarget);

        await goals.SetPageSettingsAsync(new GS.GoalPageSettings(G.GoalWeekStart.Monday, GS.GoalHeatmapLabels.All, new G.GoalExtraTiles(Streak: true)));
        await goals.SetUiPreferencesAsync(new GS.GoalUiPreferences([GS.GoalDefaults.WorkAreaId], 999, GS.GoalListView.All));
        Check("r4t2/options: Options defaults (week starts Sun, labels All (owner 2026-11-14), extra tiles off); saved values come back clamped",
            GS.GoalPageSettings.Default is { WeekStart: G.GoalWeekStart.Sunday, HeatmapLabels: GS.GoalHeatmapLabels.All, ExtraTiles: { Streak: false, Total: false } }
            && GS.GoalUiPreferences.Default is { ListWidth: 470, ListView: GS.GoalListView.ByArea }
            && new GS.GoalStore(gDocs, gProtector, gClock) is var prefsStore && prefsStore.LoadBlocking()
            && prefsStore.PageSettings.WeekStart == G.GoalWeekStart.Monday && prefsStore.Ui is { ListWidth: 560, ListView: GS.GoalListView.All });

        var gBackups = new AccountabiliBuddy.App.Services.Backup.BackupService(gConfig, gDocs, new SqliteActivityLog(gDb, gProtector), gProtector, gClock, gDir)
        {
            Goals = AccountabiliBuddy.App.Services.Backup.BackupAccess.Goals(gStore),
        };
        foreach (string key in GS.GoalStore.SealedKeys)
        {
            gBackups.DeviceRestorers[key] = value => gStore.RestoreListAsync(key, value);
        }

        foreach (string key in new[] { GS.GoalStore.UiKey, GS.GoalStore.SettingsKey })
        {
            gBackups.DeviceRestorers[key] = value => gStore.RestoreDisplayAsync(key, value);
        }

        gBackups.DeviceRestorers[GS.GoalStore.DeepWorkKey] = goals.RestoreDeepWorkAsync;
        await goals.SetDeepWorkWeeklyAsync(300);
        gClock.Now += gWait + TimeSpan.FromSeconds(1);
        await goals.ApplyPendingIfReadyAsync();
        await goals.SetDeepWorkWeeklyAsync(240);

        // Review fix 3: Deep work's waiting changes live in a state document, never in the device setting (or a backup).
        string rawDeepWork = (await gDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkKey)).GetRawText();
        string rawPending = (await gDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkPendingKey)).GetRawText();
        Check("r4t2fix/pending: the waiting change is in 'goals.deepWork.pending' (state, not backed up); 'goals.deepWork' holds the weekly target only",
            !rawDeepWork.Contains("pending", StringComparison.OrdinalIgnoreCase) && rawDeepWork.Contains("300", StringComparison.Ordinal)
            && rawPending.Contains("240", StringComparison.Ordinal)
            && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.StateKeys.Contains(GS.GoalStore.DeepWorkPendingKey)
            && !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice(GS.GoalStore.DeepWorkPendingKey),
            rawDeepWork + " / " + rawPending);

        string deviceJson = await gBackups.CreateKindJsonAsync(AccountabiliBuddy.App.Services.Backup.BackupKind.DeviceSettings);
        var content = AccountabiliBuddy.App.Services.Backup.BackupService.ReadContent(deviceJson);
        Check("r4t2fix/backup: This PC's settings hold Deep work's weekly target and the page's settings, no goal list and no waiting change",
            content.Device is { } device && device.ContainsKey(GS.GoalStore.DeepWorkKey) && device.ContainsKey(GS.GoalStore.UiKey)
            && device.ContainsKey(GS.GoalStore.SettingsKey) && !GS.GoalStore.SealedKeys.Any(device.ContainsKey)
            && !device.ContainsKey(GS.GoalStore.DeepWorkPendingKey) && !device.ContainsKey(GS.GoalStore.MarkerKey)
            && !device[GS.GoalStore.DeepWorkKey].GetRawText().Contains("pending", StringComparison.OrdinalIgnoreCase)
            && content.Goals is null && !deviceJson.Contains("Spanish", StringComparison.Ordinal));

        // Review fix 1: the goals go with the task lists, readable inside the backup; notes and reasons only with a password.
        string sealedItems = (await gDocs.LoadAsync<JsonElement>(GS.GoalStore.ItemsKey)).GetProperty("data").GetString()!;
        string plainTasksJson = await gBackups.CreateKindJsonAsync(AccountabiliBuddy.App.Services.Backup.BackupKind.TaskLists);
        string secretTasksJson = await gBackups.CreateKindJsonAsync(AccountabiliBuddy.App.Services.Backup.BackupKind.TaskLists, includeSecrets: true);
        var plainContent = AccountabiliBuddy.App.Services.Backup.BackupService.ReadContent(plainTasksJson);
        var secretContent = AccountabiliBuddy.App.Services.Backup.BackupService.ReadContent(secretTasksJson);
        Check("r4t2fix/backup: the task-lists backup carries the goals readable (names like task titles), never this PC's sealed blob",
            plainContent.Goals is JsonElement && plainContent.Parts.HasFlag(AccountabiliBuddy.App.Services.Backup.BackupParts.TaskLists)
            && plainTasksJson.Contains("Spanish practice", StringComparison.Ordinal) && plainTasksJson.Contains("Secret hobbies", StringComparison.Ordinal)
            && !plainTasksJson.Contains(sealedItems[..40], StringComparison.Ordinal));
        Check("r4t2fix/backup: without a password no goal notes, reminder reasons or review notes; with one, all of them",
            !plainTasksJson.Contains("very private note", StringComparison.Ordinal) && !plainTasksJson.Contains("private reason", StringComparison.Ordinal)
            && !plainTasksJson.Contains("review secret", StringComparison.Ordinal)
            && secretTasksJson.Contains("very private note", StringComparison.Ordinal) && secretTasksJson.Contains("private reason", StringComparison.Ordinal)
            && secretTasksJson.Contains("review secret", StringComparison.Ordinal));

        // Later edits: Spanish deleted, a weekly target raised; then the backups come back.
        await goals.DeleteGoalAsync(spanishId);
        Check("r4t2fix/nit: a deleted goal's tombstone keeps no name, notes or sources",
            goals.Lists.Goals.Single(goal => goal.Id == spanishId) is { IsLive: false, Name: "", Notes: null, Sources.Count: 0 });
        await goals.SetDeepWorkWeeklyAsync(900);
        await goals.SetPageSettingsAsync(GS.GoalPageSettings.Default);
        var restoreTasks = await gBackups.RestoreAsync(secretContent, AccountabiliBuddy.App.Services.Backup.BackupParts.TaskLists, overwrite: true);
        var restore = await gBackups.RestoreAsync(content, AccountabiliBuddy.App.Services.Backup.BackupParts.DeviceSettings, overwrite: true);
        string restoreNotes = string.Join(" | ", restoreTasks.Summary.Concat(restore.Summary));
        Check("r4t2/backup: the round trip brings the goals back (a deleted goal returns with its name and notes; Deep work stays one)",
            goals.Lists.Goals.SingleOrDefault(goal => goal.Id == spanishId) is { IsLive: true, Name: "Spanish practice", Notes: "very private note" }
            && goals.Lists.Goals.Count(goal => goal.Id == G.Goal.DeepWorkId) == 1 && goals.Lists.Reminders.Any(reminder => reminder.Reason == "private reason")
            && goals.Store.PageSettings.WeekStart == G.GoalWeekStart.Monday && restoreNotes.Contains("Goals restored", StringComparison.Ordinal), restoreNotes);
        Check("r4t2/backup: a lower Deep work weekly target in the backup waits like a change made here (no waiting change travels)",
            goals.DeepWorkSettings is { WeeklyMinutes: 900, PendingWeekly: { Amount: 300.0 } } && restoreNotes.Contains("waits", StringComparison.Ordinal), restoreNotes);
        await gBackups.RestoreAsync(plainContent, AccountabiliBuddy.App.Services.Backup.BackupParts.TaskLists, overwrite: true);
        Check("r4t2fix/backup: restoring a backup made without a password keeps this PC's notes and reasons",
            goals.Lists.Goals.Single(goal => goal.Id == spanishId).Notes == "very private note"
            && goals.Lists.Reminders.Any(reminder => reminder.Reason == "private reason") && goals.Lists.Reviews.Any(review => review.Notes == "review secret"));
        gSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await goals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Weekly);
        var inSession = await gBackups.RestoreAsync(content, AccountabiliBuddy.App.Services.Backup.BackupParts.DeviceSettings, overwrite: true);
        Check("r4t2/backup: during a session the lower weekly target isn't restored (note says so)",
            goals.DeepWorkSettings is { WeeklyMinutes: 900, PendingWeekly: null } && inSession.Summary.Any(line => line.Contains("during a session", StringComparison.Ordinal)),
            string.Join(" | ", inSession.Summary));
        gEngine.EndSession();

        // Another PC: a protector that can't open this PC's blobs.
        string pDir = NewGoalsDir();
        var pDb = new LocalDatabase(pDir);
        var pDocs = new SqliteJsonDocumentStore(pDb, gClock);
        var otherPc = new OtherPcProtector();
        var pStore = new GS.GoalStore(pDocs, otherPc, gClock);
        GS.GoalsMigration.RunBlocking(pDb, pStore, gClock, pDir);
        var pBackups = new AccountabiliBuddy.App.Services.Backup.BackupService(
            new ConfigurationService(new SqliteProfileStore(pDb, gClock), pDocs, gClock), pDocs, new SqliteActivityLog(pDb, otherPc), otherPc, gClock, pDir)
        {
            Goals = AccountabiliBuddy.App.Services.Backup.BackupAccess.Goals(pStore),
        };
        var pRestore = await pBackups.RestoreAsync(secretContent, AccountabiliBuddy.App.Services.Backup.BackupParts.TaskLists, overwrite: true);
        string pSealed = (await pDocs.LoadAsync<JsonElement>(GS.GoalStore.ItemsKey)).GetProperty("data").GetString()!;
        Check("r4t2fix/backup: on another PC the task-lists backup restores the goals (notes too), re-sealed with that PC's key",
            pStore.Lists.Goals.Any(goal => goal is { Name: "Spanish practice", Notes: "very private note", IsLive: true })
            && pStore.Lists.Areas.Any(area => area.Name == "Secret hobbies") && pStore.Lists.Goals.Count(goal => goal.IsDeepWork) == 1
            && otherPc.Unprotect(Convert.FromBase64String(pSealed)) is string reopened && reopened.Contains("Spanish practice", StringComparison.Ordinal)
            && gProtector.Unprotect(Convert.FromBase64String(pSealed)) is null,
            string.Join(" | ", pRestore.Summary));
        JsonElement firstPcBlob = await gDocs.LoadAsync<JsonElement>(GS.GoalStore.ItemsKey);
        Check("r4t2fix/backup: an older device backup's sealed list from another PC is refused with a note naming that; a damaged one says damaged",
            await pStore.RestoreListAsync(GS.GoalStore.ItemsKey, firstPcBlob) is string foreign && foreign.Contains("another PC", StringComparison.Ordinal)
            && await gStore.RestoreListAsync(GS.GoalStore.ItemsKey, JsonSerializer.SerializeToElement(new { data = "%%% not base64" })) is string damaged
            && damaged.Contains("damaged", StringComparison.Ordinal) && goals.Lists.Goals.Any(goal => goal.Id == spanishId && goal.IsLive));
        await goals.DeleteGoalAsync(spanishId);
        var legacyDevice = new Dictionary<string, JsonElement> { [GS.GoalStore.ItemsKey] = firstPcBlob };
        var legacyContent = new AccountabiliBuddy.App.Services.Backup.BackupContent(
            gClock.Now, "0.1.129", false, null, null, null, null, null, null, Kind: "device", Platform: "pc", Device: legacyDevice);
        await gBackups.RestoreAsync(legacyContent, AccountabiliBuddy.App.Services.Backup.BackupParts.DeviceSettings, overwrite: true);
        Check("r4t2fix/backup: an older device backup's sealed goal list still restores on the same PC, through the store",
            goals.Lists.Goals.Any(goal => goal.Id == spanishId && goal.IsLive && goal.Name == "Spanish practice"));

        // Restore guards (review NIT): areas first, no other goal built in, allowed sources only, no Deep work entry, never a dead area.
        Guid strayId = Guid.NewGuid();
        Guid fakeBuiltInId = Guid.NewGuid();
        var guarded = new GS.GoalLists(
            [],
            [
                spanish with { Id = strayId, Name = "Stray", AreaId = Guid.NewGuid(), Sources = [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthWeight), new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)] },
                spanish with { Id = fakeBuiltInId, Name = "Fake built in", BuiltIn = true },
            ],
            [new G.GoalEntry(Guid.NewGuid(), G.Goal.DeepWorkId, gToday, null, 50, G.GoalEntrySource.Hand, gClock.Now)],
            [],
            []);
        await gStore.ImportAsync(guarded, replace: true, includesNotes: true);
        Check("r4t2fix/nit: a backup's goals pass the store's guards (a goal with a missing area goes to Work, Coming-soon source dropped, no second built-in goal, no Deep work entry)",
            goals.Lists.Goals.SingleOrDefault(goal => goal.Id == strayId) is { IsLive: true, BuiltIn: false } stray && stray.AreaId == GS.GoalDefaults.WorkAreaId
            && stray.Sources.All(rule => rule.Type == G.GoalSourceType.Hand) && stray.Sources.Count == 1
            && goals.Lists.Goals.All(goal => goal.Id != fakeBuiltInId) && goals.Lists.Goals.Count(goal => goal.IsDeepWork) == 1
            && goals.Lists.Entries.All(entry => entry.GoalId != G.Goal.DeepWorkId) && goals.Lists.Areas.Any(area => area.Id == GS.GoalDefaults.WorkAreaId && area.IsLive));

        // R4 milestone review fix 2: no waiting change or second target comes in on another goal; entries and reminders only for live goals.
        Guid importedId = Guid.NewGuid();
        Guid deletedId = Guid.NewGuid();
        await goals.AddGoalAsync(spanish with { Id = deletedId, Name = "Gone" });
        await goals.DeleteGoalAsync(deletedId);
        var withPending = new GS.GoalLists(
            [],
            [spanish with
            {
                Id = importedId,
                Name = "Imported",
                Target = spanish.Target with { Amount = 20, PendingChange = new G.GoalPendingChange(5, gClock.Now.AddDays(1)) },
                SecondTarget = new G.GoalTarget(G.GoalPeriod.Week, 100, G.GoalUnit.Minutes),
            }],
            [
                new G.GoalEntry(Guid.NewGuid(), importedId, gToday, null, 10, G.GoalEntrySource.Hand, gClock.Now),
                new G.GoalEntry(Guid.NewGuid(), Guid.NewGuid(), gToday, null, 10, G.GoalEntrySource.Hand, gClock.Now),
                new G.GoalEntry(Guid.NewGuid(), deletedId, gToday, null, 10, G.GoalEntrySource.Hand, gClock.Now),
            ],
            [
                new G.GoalReminder(Guid.NewGuid(), importedId, G.GoalReminderDays.EveryDay, new TimeOnly(8, 0), 0, gClock.Now),
                new G.GoalReminder(Guid.NewGuid(), Guid.NewGuid(), G.GoalReminderDays.EveryDay, new TimeOnly(8, 0), 0, gClock.Now),
                new G.GoalReminder(Guid.NewGuid(), deletedId, G.GoalReminderDays.EveryDay, new TimeOnly(8, 0), 0, gClock.Now),
            ],
            []);
        await gStore.ImportAsync(withPending, replace: true, includesNotes: true);
        Check("r4ms/import: a backup's goal comes in without a waiting change or a second target (its target amount kept)",
            goals.Lists.Goals.SingleOrDefault(goal => goal.Id == importedId) is { Target: { Amount: 20.0, PendingChange: null }, SecondTarget: null });
        Check("r4ms/import: entries and reminders come in only for goals live after the merge (not an unknown or a deleted goal)",
            goals.Lists.Entries.Count(entry => entry.GoalId == importedId) == 1 && goals.Lists.Reminders.Count(reminder => reminder.GoalId == importedId) == 1
            && goals.Lists.Entries.All(entry => entry.GoalId != deletedId && goals.Lists.Goals.Any(goal => goal.Id == entry.GoalId))
            && goals.Lists.Reminders.All(reminder => reminder.GoalId != deletedId && goals.Lists.Goals.Any(goal => goal.Id == reminder.GoalId)));

        // R4 milestone review NIT: an older goals.deepWork with a waiting change never travels in a device backup.
        await gDocs.SaveAsync(GS.GoalStore.DeepWorkKey, new { weeklyMinutes = 300, trackTimeOnly = false, pendingWeekly = new { amount = 100.0, appliesAt = gClock.Now } });
        string strippedJson = await gBackups.CreateKindJsonAsync(AccountabiliBuddy.App.Services.Backup.BackupKind.DeviceSettings);
        var stripped = AccountabiliBuddy.App.Services.Backup.BackupService.ReadContent(strippedJson);
        Check("r4ms/pending: a device backup strips a waiting change left in an older goals.deepWork (the weekly target travels)",
            stripped.Device is { } strippedDevice && strippedDevice[GS.GoalStore.DeepWorkKey].GetRawText() is var deepWorkBackup
            && !deepWorkBackup.Contains("pending", StringComparison.OrdinalIgnoreCase) && deepWorkBackup.Contains("300", StringComparison.Ordinal),
            strippedJson.Length > 0 ? "" : "empty");
        await gDocs.SaveAsync(GS.GoalStore.DeepWorkKey, new { weeklyMinutes = goals.DeepWorkSettings.WeeklyMinutes, trackTimeOnly = goals.DeepWorkSettings.TrackTimeOnly });

        // Review fix 3: the first build's waiting changes in "goals.deepWork" move to the state document once.
        string mDir = NewGoalsDir();
        var mDb = new LocalDatabase(mDir);
        var mDocs = new SqliteJsonDocumentStore(mDb, gClock);
        GS.GoalsMigration.RunBlocking(mDb, new GS.GoalStore(mDocs, gProtector, gClock), gClock, mDir);
        await mDocs.SaveAsync(GS.GoalStore.DeepWorkKey, new { weeklyMinutes = 600, trackTimeOnly = false, pendingWeekly = new { amount = 300.0, appliesAt = gClock.Now.AddMinutes(5) } });
        var mStore = new GS.GoalStore(mDocs, gProtector, gClock);
        GS.GoalModelState mState = GS.GoalsMigration.RunBlocking(mDb, mStore, gClock, mDir);
        Check("r4t2fix/pending: an older 'goals.deepWork' with a waiting change moves it to 'goals.deepWork.pending' once (kept, not lost)",
            mState == GS.GoalModelState.Ready && mStore.DeepWork is { WeeklyMinutes: 600, PendingWeekly.Amount: 300.0 }
            && !(await mDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkKey)).GetRawText().Contains("pending", StringComparison.OrdinalIgnoreCase)
            && (await mDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkPendingKey)).GetRawText().Contains("300", StringComparison.Ordinal));
        string nDir = NewGoalsDir();
        var nDb = new LocalDatabase(nDir);
        var nDocs = new SqliteJsonDocumentStore(nDb, gClock);
        GS.GoalsMigration.RunBlocking(nDb, new GS.GoalStore(nDocs, gProtector, gClock), gClock, nDir);
        await nDocs.SaveAsync(GS.GoalStore.DeepWorkKey, new { weeklyMinutes = 600, trackTimeOnly = false, pendingWeekly = new { amount = 300.0, appliesAt = gClock.Now } });
        await nDocs.SaveAsync(GS.GoalStore.ItemsKey, new { data = Convert.ToBase64String(new byte[] { 7, 7, 7 }) });
        GS.GoalModelState nState = GS.GoalsMigration.RunBlocking(nDb, new GS.GoalStore(nDocs, gProtector, gClock), gClock, nDir);
        Check("r4ms/pending: the waiting change moves out of goals.deepWork even when a goal list can't be read (Unreadable)",
            nState == GS.GoalModelState.Unreadable
            && !(await nDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkKey)).GetRawText().Contains("pending", StringComparison.OrdinalIgnoreCase)
            && (await nDocs.LoadAsync<JsonElement>(GS.GoalStore.DeepWorkPendingKey)).GetRawText().Contains("300", StringComparison.Ordinal));

        // Unbalanced and failed first runs: no marker, the app keeps working, the next start tries again.
        string uDir = NewGoalsDir();
        var uDb = new LocalDatabase(uDir);
        var uDocs = new SqliteJsonDocumentStore(uDb, gClock);
        G.Goal twin = spanish with { Name = "Twin" };
        string twinsJson = JsonSerializer.Serialize(new List<G.Goal> { twin, twin with { Name = "Twin 2" } }, SyncJson.Options);
        await uDocs.SaveAsync(GS.GoalStore.ItemsKey, new { data = Convert.ToBase64String(gProtector.Protect(twinsJson)) });
        var uStore = new GS.GoalStore(uDocs, gProtector, gClock);
        GS.GoalModelState unbalanced = GS.GoalsMigration.RunBlocking(uDb, uStore, gClock, uDir);
        var uDaily = new GoalService(uDocs);
        uDaily.LoadBlocking();
        await uDaily.SetAsync(75);
        var uGoals = new GS.GoalsService(uStore, uDaily, gSessions, gClock, () => false, () => false, () => gWait);
        Check("r4t2/migration: an unbalanced first run (an id twice) leaves no marker; goals refuse changes; the daily goal still works",
            unbalanced == GS.GoalModelState.NotMigrated && (await uDocs.LoadAsync<JsonElement?>(GS.GoalStore.MarkerKey)) is null
            && await uGoals.AddGoalAsync(spanish with { Id = Guid.NewGuid() }) == GS.GoalChangeResult.NotAvailable
            && await uGoals.SetDeepWorkWeeklyAsync(300) == GS.GoalChangeResult.NotAvailable
            && uDaily.Current.DailyMinutes == 75 && File.ReadAllText(Path.Combine(uDir, GS.GoalsMigration.LogFileName)).Contains("don't balance", StringComparison.Ordinal)
            && !File.ReadAllText(Path.Combine(uDir, GS.GoalsMigration.LogFileName)).Contains("Twin", StringComparison.Ordinal));

        string fDir = NewGoalsDir();
        var fDb = new LocalDatabase(fDir);
        var fDocs = new SqliteJsonDocumentStore(fDb, gClock);
        await fDocs.SaveAsync(GS.GoalStore.AreasKey, new { data = "not base64 at all" });
        var fStore = new GS.GoalStore(fDocs, gProtector, gClock);
        GS.GoalModelState failedRun = GS.GoalsMigration.RunBlocking(fDb, fStore, gClock, fDir);
        bool unreadableKept = (await fDocs.LoadAsync<JsonElement>(GS.GoalStore.AreasKey)).GetRawText().Contains("not base64", StringComparison.Ordinal);
        int fBackups = Directory.GetFiles(fDb.BackupFolder).Length;
        await fDocs.DeleteAsync(GS.GoalStore.AreasKey);
        var fStore2 = new GS.GoalStore(fDocs, gProtector, gClock);
        GS.GoalModelState retried = GS.GoalsMigration.RunBlocking(fDb, fStore2, gClock, fDir);
        Check("r4t2/migration: a failed first run (a document it can't open) leaves no marker and doesn't write over it; the next start tries again with no second backup",
            failedRun == GS.GoalModelState.NotMigrated && unreadableKept && fBackups == 1
            && retried == GS.GoalModelState.Ready && fStore2.Lists.Goals.Count == 1 && Directory.GetFiles(fDb.BackupFolder).Length == 1);

        await fDocs.SaveAsync(GS.GoalStore.ItemsKey, new { data = Convert.ToBase64String(new byte[] { 9, 9, 9 }) });
        var closed = new GS.GoalStore(fDocs, gProtector, gClock);
        GS.GoalModelState closedState = GS.GoalsMigration.RunBlocking(fDb, closed, gClock, fDir);
        Check("r4t2/migration: marker stored but a list can't be read: Unreadable, empty, nothing saved over it, no rebuild on a guess",
            closedState == GS.GoalModelState.Unreadable && closed.Lists.Goals.Count == 0
            && !await closed.ChangeAsync(null, (lists, now) => GS.GoalsMigration.Seed(lists, now))
            && (await fDocs.LoadAsync<JsonElement>(GS.GoalStore.ItemsKey)).GetRawText().Contains("CQkJ", StringComparison.Ordinal)
            && await closed.RestoreListAsync(GS.GoalStore.ItemsKey, JsonSerializer.SerializeToElement(new { data = "x" })) is string closedNote
            && closedNote.Contains("aren't ready", StringComparison.Ordinal));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string folder in new[] { gDir, uDir, fDir, pDir, mDir, nDir })
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
