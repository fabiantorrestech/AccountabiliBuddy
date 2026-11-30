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

/// <summary>Round 2 R5 milestone review fixes (S1, S3, NIT1, NIT2, NIT3; own temp database).</summary>
internal static class GoalsReviewFixesChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var store = w.Store;
        var msProtector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string msDir = DataDirGuard.NewFolder("r5ms");
        DateTimeOffset MsAt(DateOnly day, int hour, int minute = 0)
        {
            DateTime local = day.ToDateTime(new TimeOnly(hour, minute));
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var msMonday = new DateOnly(2026, 11, 9);
        var msWednesday = msMonday.AddDays(2);
        var msClock = new Clock(MsAt(msMonday, 10));
        var msDb = new LocalDatabase(msDir);
        var msDocs = new SqliteJsonDocumentStore(msDb, msClock);
        var msConfig = new ConfigurationService(new SqliteProfileStore(msDb, msClock), msDocs, msClock);
        var msEngine = new SessionEngine(msClock);
        var msSessions = new SessionController(msEngine, msConfig, msClock);
        var msDaily = new GoalService(msDocs);
        msDaily.LoadBlocking();
        bool firstRunNoChoice = !msDaily.HasChoice;
        var msStore = new GS.GoalStore(msDocs, msProtector, msClock);
        GS.GoalsMigration.RunBlocking(msDb, msStore, msClock, msDir);
        var msGoals = new GS.GoalsService(msStore, msDaily, msSessions, msClock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        var msData = new GS.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, msStore, msClock);
        await msData.ReloadAsync();

        // NIT1: a first choice isn't a loosening (no daily goal chosen yet on this PC: the setup assistant writes it as chosen).
        await msDaily.SetAsync(30);
        var msDailyReloaded = new GoalService(msDocs);
        msDailyReloaded.LoadBlocking();
        string setupSource = File.ReadAllText(@"C:\Users\fblz\Documents\Developer\repos\AccountabiliBuddy-tasks-ui\src\AccountabiliBuddy.App\ViewModels\SetupAssistantViewModel.cs");
        int firstChoice = setupSource.IndexOf("if (Goal is { HasChoice: false })", StringComparison.Ordinal);
        int oneRule = setupSource.IndexOf("else if (SetDailyGoal is { } setDaily)", StringComparison.Ordinal);
        Check("r5ms/nit1: on a first run no daily goal is chosen yet (HasChoice off); the setup assistant then writes its choice directly (even a lower one), afterwards through the one rule",
            firstRunNoChoice && msDaily.HasChoice && msDaily.Current.DailyMinutes == 30 && msDailyReloaded.HasChoice
            && firstChoice > 0 && oneRule > firstChoice);
        await msDaily.SetAsync(120);

        // S1: a stored "Today" reminder keeps its day when the goal is saved again later.
        Guid floss = Guid.NewGuid();
        await msGoals.AddGoalAsync(new G.Goal(floss, GS.GoalDefaults.WorkAreaId, "Floss", "self_improvement", "#2A9D8F", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Day, null, G.GoalUnit.YesNo), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.Hand)], MsAt(msMonday.AddDays(-10), 9), 1, msClock.Now));
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel MsEditor(DateOnly today) => new(msGoals, msData, AccountabiliBuddy.App.ViewModels.GoalEditorLookups.Empty,
            msStore.Lists.Goals.First(goal => goal.Id == floss), AccountabiliBuddy.App.ViewModels.GoalEditSection.Reminders, today, TimeZoneInfo.Local);
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel onMonday = MsEditor(msMonday);
        onMonday.Reminders.AddReminderCommand.Execute(null);
        onMonday.Reminders.Rows[0].DayIndex = 0; // Today
        onMonday.Reminders.Rows[0].TimeText = "8:00 PM";
        await onMonday.SaveAsync();
        G.GoalReminder mondays = msStore.Lists.Reminders.Single(item => item.GoalId == floss && item.IsLive);
        msClock.Now = MsAt(msWednesday, 10);
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel onWednesday = MsEditor(msWednesday);
        onWednesday.Name = "Floss daily";
        await onWednesday.SaveAsync();
        G.GoalReminder afterEdit = msStore.Lists.Reminders.Single(item => item.GoalId == floss && item.IsLive);
        var msSource = new GS.GoalReminderSource(msGoals, msData, msClock);
        msClock.Now = MsAt(msWednesday, 20, 30);
        bool quietWednesday = msSource.Entries(msClock.Now).All(entry => entry.ReminderId != mondays.Id);
        Check("r5ms/s1: Monday's 'Today 8 PM' reminder, after the goal is renamed and saved on Wednesday, keeps Monday, isn't re-saved, and doesn't ring Wednesday",
            mondays.Date == msMonday && afterEdit.Date == msMonday && afterEdit.EditedAt == mondays.EditedAt && quietWednesday
            && msStore.Lists.Goals.First(goal => goal.Id == floss).Name == "Floss daily",
            $"{mondays.Date} {afterEdit.Date} {afterEdit.EditedAt == mondays.EditedAt} {quietWednesday}");
        AccountabiliBuddy.App.ViewModels.GoalEditorViewModel repick = MsEditor(msWednesday);
        repick.Reminders.Rows[0].DayIndex = 1;
        repick.Reminders.Rows[0].DayIndex = 0;
        await repick.SaveAsync();
        Check("r5ms/s1: picking Today again (or a new Today row) is for today",
            msStore.Lists.Reminders.Single(item => item.GoalId == floss && item.IsLive).Date == msWednesday);

        // NIT2: a damaged reminder-state document reads as no marks (no crash on refresh).
        await msDocs.SaveAsync(GS.GoalStore.ReminderStateKey, new { });
        var damaged = new GS.GoalStore(msDocs, msProtector, msClock);
        GS.GoalsMigration.RunBlocking(msDb, damaged, msClock, msDir);
        await msDocs.SaveAsync(GS.GoalStore.ReminderStateKey, new { marks = (object?)null });
        var damagedNull = new GS.GoalStore(msDocs, msProtector, msClock);
        GS.GoalsMigration.RunBlocking(msDb, damagedNull, msClock, msDir);
        var damagedGoals = new GS.GoalsService(damaged, msDaily, msSessions, msClock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        var damagedData = new GS.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, damaged, msClock);
        await damagedData.ReloadAsync();
        bool refreshed;
        try
        {
            refreshed = new GS.GoalReminderSource(damagedGoals, damagedData, msClock).Entries(msClock.Now) is not null;
        }
        catch (NullReferenceException)
        {
            refreshed = false;
        }

        Check("r5ms/nit2: a damaged goals.reminderState ('{}' or marks null) loads as no marks and reminders still refresh",
            damaged.ReminderState.Marks is { Count: 0 } && damagedNull.ReminderState.Marks is { Count: 0 } && refreshed);

        // S3: a lower daily goal from a backup goes through the one rule.
        Func<int, Task<string?>> msSetDaily = async minutes => msGoals.DailyGoalNote(await msGoals.SetDailyGoalAsync(minutes));
        AccountabiliBuddy.App.Services.Backup.SyncedSettingsAccess restore = AccountabiliBuddy.App.Services.Backup.BackupAccess.Synced(null!, null!, msDaily, null!, msSetDaily);
        string? lowerNote = await restore.RestoreGoal(JsonSerializer.SerializeToElement(new GoalSettings(60), SyncJson.Options));
        bool waits = msDaily.Current.DailyMinutes == 120 && msGoals.DeepWorkSettings.PendingDaily is { Amount: 60 } && lowerNote is string waitNote
            && waitNote.StartsWith("Daily goal from the backup:", StringComparison.Ordinal) && waitNote.Contains("waits until", StringComparison.Ordinal);
        await msGoals.CancelDeepWorkPendingAsync(GS.DeepWorkTargetKind.Daily);
        msSessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        string? sessionNote = await restore.RestoreGoal(JsonSerializer.SerializeToElement(new GoalSettings(60), SyncJson.Options));
        bool refused = msDaily.Current.DailyMinutes == 120 && msGoals.DeepWorkSettings.PendingDaily is null && sessionNote is string refusedNote
            && refusedNote.Contains("during a session", StringComparison.Ordinal);
        string? raiseNote = await restore.RestoreGoal(JsonSerializer.SerializeToElement(new GoalSettings(150), SyncJson.Options));
        msEngine.EndSession();
        string appSource = File.ReadAllText(@"C:\Users\fblz\Documents\Developer\repos\AccountabiliBuddy-tasks-ui\src\AccountabiliBuddy.App\App.axaml.cs");
        Check("r5ms/s3: restoring a lower daily goal from a backup waits (and says so) outside a session, is refused during one; a higher one applies at once; the app wires it",
            waits && refused && raiseNote is null && msDaily.Current.DailyMinutes == 150
            && appSource.Contains("BackupAccess.Synced(sleepSettings, dayBarSettings, goal, guidance, minutes => SetDailyGoalAsync(goal, minutes))", StringComparison.Ordinal),
            $"{waits} {refused} {raiseNote}");

        // NIT3: a change to another Settings › Goals row doesn't store the weekly review (the What's new "goals.page" entry stays unset).
        var msSettings = new AccountabiliBuddy.App.ViewModels.GoalsSettingsViewModel(msGoals);
        msSettings.WeekStartIndex = 1;
        msSettings.StreakTile = true;
        await msSettings.SaveAsync();
        bool reviewUntouched = msStore.PageSettings.Review is null && msStore.PageSettings.WeekStart == G.GoalWeekStart.Monday;
        msSettings.ReviewDayIndex = (int)DayOfWeek.Sunday + 1;
        await msSettings.SaveAsync();
        Check("r5ms/nit3: changing only the week start or tiles leaves the review unstored; choosing the review day stores it",
            reviewUntouched && msStore.PageSettings.Review is { Day: DayOfWeek.Sunday });

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(msDir, true); } catch (IOException) { }
    }
}
