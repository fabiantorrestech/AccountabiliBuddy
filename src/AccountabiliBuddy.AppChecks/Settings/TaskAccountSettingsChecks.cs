using System.Reflection;
using System.Text;
using System.Text.Json;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.Services.Backup;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;

namespace AccountabiliBuddy.AppChecks.Settings;

/// <summary>
/// M3.4 / M7 task 2: the account's Tasks settings (default view, picked calendar, "Task reminders ring on") in sync: the field-by-field merge,
/// the sync file part and its old readers, then the App side (migration of the old device-local values, the views, the chooser, backups).
/// </summary>
internal static class TaskAccountSettingsChecks
{
    private static readonly TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test-8", TimeSpan.FromHours(-8), "Test", "Test");
    private static readonly DateTimeOffset now = new(2026, 11, 11, 15, 0, 0, TimeSpan.FromHours(-8));
    private static readonly Guid pcA = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid pcB = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid phone = Guid.Parse("33333333-0000-0000-0000-000000000003");

    public static async Task RunAsync()
    {
        MergeFieldByField();
        SyncFilePart();
        RingOn();
        await AppServicesAsync();
    }

    private static string J<T>(T value) => JsonSerializer.Serialize(value, SyncJson.Options);

    private static Guid G(int n) => Guid.Parse($"aaaaaaaa-0000-0000-0000-{n:D12}");

    private static TaskFieldStamp S(double minutesAgo, Guid by) => new(now.AddMinutes(-minutesAgo), by);

    // ---------- 1. Merge: field by field, both orders ----------
    private static void MergeFieldByField()
    {
        var a = new SyncTaskAccountSettings(G(1), S(5, pcA), "a@example.com", S(30, pcA));
        var b = new SyncTaskAccountSettings(G(2), S(20, pcB), "b@example.com", S(10, pcB));
        SyncTaskAccountSettings ab = TaskAccountSettingsMerge.Merge(a, b, now);
        SyncTaskAccountSettings ba = TaskAccountSettingsMerge.Merge(b, a, now);
        Check("merge: newest per field (view from A, calendar from B)", ab.DefaultViewId == G(1) && ab.PickedCalendarId == "b@example.com", J(ab));
        Check("merge: both orders give the same", J(ab) == J(ba), J(ab) + " | " + J(ba));

        var tieA = new SyncTaskAccountSettings(G(1), S(5, pcA));
        var tieB = new SyncTaskAccountSettings(G(2), S(5, pcB));
        Check("merge: same time -> the device id decides, both orders", TaskAccountSettingsMerge.Merge(tieA, tieB, now).DefaultViewId == G(2)
            && TaskAccountSettingsMerge.Merge(tieB, tieA, now).DefaultViewId == G(2));
        var tieV1 = new SyncTaskAccountSettings(null, null, "x@example.com", S(5, pcA));
        var tieV2 = new SyncTaskAccountSettings(null, null, "y@example.com", S(5, pcA));
        Check("merge: same time and device -> the value decides, both orders",
            TaskAccountSettingsMerge.Merge(tieV1, tieV2, now).PickedCalendarId == TaskAccountSettingsMerge.Merge(tieV2, tieV1, now).PickedCalendarId);

        var stampedOff = new SyncTaskAccountSettings(null, null, null, S(1, pcB));
        Check("merge: a stamped 'off' beats an older pick (both orders)",
            TaskAccountSettingsMerge.Merge(a, stampedOff, now).PickedCalendarId is null && TaskAccountSettingsMerge.Merge(stampedOff, a, now).PickedCalendarId is null);
        Check("merge: an unstamped field never wins over a stamped one", TaskAccountSettingsMerge.Merge(new SyncTaskAccountSettings(G(9)), a, now).DefaultViewId == G(1)
            && TaskAccountSettingsMerge.Merge(a, SyncTaskAccountSettings.Empty, now) == TaskAccountSettingsMerge.Merge(SyncTaskAccountSettings.Empty, a, now));
        var future = new SyncTaskAccountSettings(G(7), new TaskFieldStamp(now.AddDays(3), phone));
        SyncTaskAccountSettings clamped = TaskAccountSettingsMerge.Merge(future, null, now);
        Check("merge: a stamp far ahead counts as 2 minutes ahead", clamped.DefaultViewStamp!.At == now + SharedListMerge.FutureLimit);
        var ahead = new SyncTaskAccountSettings(G(7), new TaskFieldStamp(now.AddMinutes(1), phone));
        SyncTaskAccountSettings later = TaskAccountSettingsEdits.WithDefaultView(ahead, G(8), now, pcA);
        Check("edit: a choice made after seeing a value a minute ahead still wins (stamped just after it)",
            later.DefaultViewStamp!.At > ahead.DefaultViewStamp!.At && TaskAccountSettingsMerge.Merge(ahead, later, now).DefaultViewId == G(8)
            && TaskAccountSettingsMerge.Merge(later, ahead, now).DefaultViewId == G(8));
        Check("edit: choosing the value it already has changes nothing", TaskAccountSettingsEdits.WithDefaultView(later, G(8), now.AddHours(1), pcB) == later);
        Check("EditedAt: the newest real choice", ab.EditedAt == now.AddMinutes(-5));
    }

    // ---------- 2. Sync file: written, read, QR, old readers, lenient ----------
    private static void SyncFilePart()
    {
        var card = new SyncDeviceCard(pcA, "PC", "pc", "1", now, [], false, new Dictionary<Guid, DateTimeOffset>());
        var account = new SyncTaskAccountSettings(G(1), S(5, pcA), "me@example.com", S(4, pcA));
        var lists = new TaskLists([], [], [], [], account);
        SyncFile written = TaskListRules.WithParts(new SyncFile(1, card, [], [], null, []), lists, now, zone);
        Check("file: the part is written with the task list", written.TaskAccountSettings == account && J(written).Contains("\"taskAccountSettings\""));
        SyncFile none = TaskListRules.WithParts(new SyncFile(1, card, [], [], null, []), new TaskLists([], [], [], []), now, zone);
        Check("file: nothing chosen -> no part", none.TaskAccountSettings is null && !J(none).Contains("taskAccountSettings"));

        var key = SyncKey.FromSecret(Enumerable.Range(1, 25).Select(i => (byte)i).ToArray());
        SyncFile? opened = SyncFileCodec.Open(SyncFileCodec.Seal(written, key), key);
        Check("codec: round trip in the sealed file", opened?.TaskAccountSettings == account, J(opened?.TaskAccountSettings));
        Check("QR: the part never goes in a QR file", SyncFileBuilder.ForQr(written, zone).TaskAccountSettings is null);

        string json = J(written);
        // An older app's reader: the same file shape without the new member.
        OldReaderFile? old = JsonSerializer.Deserialize<OldReaderFile>(json, SyncJson.Options);
        Check("old reader: a file with the part reads fine (unknown member ignored)", old is { FormatVersion: 1 } && old.Device.DeviceId == pcA);
        Check("old reader: the JSON has no other changed member (taskLog, tasks, views still as before)", json.Contains("\"later\":[]"));

        string WithPart(string partJson)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            node["taskAccountSettings"] = System.Text.Json.Nodes.JsonNode.Parse(partJson);
            return node.ToJsonString();
        }

        string withBad = WithPart("{\"defaultViewId\":\"" + G(1) + "\",\"defaultViewStamp\":\"not a stamp\"}");
        SyncFile? lenient = JsonSerializer.Deserialize<SyncFile>(withBad, SyncJson.Options);
        Check("lenient: a malformed part reads as none, the file still reads", lenient is not null && lenient.TaskAccountSettings is null && lenient.Later is not null);
        string asString = WithPart("\"oops\"");
        Check("lenient: a wrong type reads as none", JsonSerializer.Deserialize<SyncFile>(asString, SyncJson.Options) is { TaskAccountSettings: null });
        string unstamped = "{\"formatVersion\":1,\"device\":" + J(card) + ",\"sessions\":[],\"drift\":[],\"dayPlan\":null,\"documents\":[],"
            + "\"taskAccountSettings\":{\"defaultViewId\":\"" + G(5) + "\",\"pickedCalendarId\":\"" + new string('x', 2000) + "\",\"pickedCalendarStamp\":{\"at\":\"2026-11-11T20:00:00Z\",\"by\":\"" + pcB + "\"}}}";
        SyncFile? cleaned = SyncFileCodec.Open(SyncFileCodec.Seal(JsonSerializer.Deserialize<SyncFile>(unstamped, SyncJson.Options)!, key), key);
        Check("codec: an unstamped value and an over-long calendar id are dropped", cleaned is not null
            && cleaned.TaskAccountSettings is { DefaultViewId: null, DefaultViewStamp: null, PickedCalendarId: null, PickedCalendarStamp: null }, J(cleaned?.TaskAccountSettings));

        // Merge from another device's file (with and without the task list).
        var mine = new TaskLists([], [], [], [], new SyncTaskAccountSettings(G(1), S(30, pcA)));
        var theirs = new SyncFile(1, card with { DeviceId = pcB }, [], [], null, [], Later: [], Tasks: [], TaskAccountSettings: new SyncTaskAccountSettings(G(2), S(10, pcB), "b@example.com", S(10, pcB)));
        TaskLists? merged = TaskListRules.MergeFile(mine, theirs, pcA, now, zone, 3);
        Check("receive: a newer choice from another device is taken", merged?.Account is { DefaultViewId: var v, PickedCalendarId: "b@example.com" } && v == G(2));
        TaskLists? onlyAccount = TaskListRules.MergeFile(mine, new SyncFile(1, card with { DeviceId = pcB }, [], [], null, [], TaskAccountSettings: theirs.TaskAccountSettings), pcA, now, zone, 3);
        Check("receive: a file with only the part still merges it", onlyAccount?.Account?.DefaultViewId == G(2));
        TaskLists? older = TaskListRules.MergeFile(mine, new SyncFile(1, card with { DeviceId = pcB }, [], [], null, [], Later: [], Tasks: []), pcA, now, zone, 3);
        Check("receive: a file without the part (older app) keeps this device's", older is null || older.Account?.DefaultViewId == G(1));
        Check("rules: the lists' other rules keep the part", TaskListRules.Normalize(mine, pcA, pcA, now).Account == mine.Account
            && TaskListRules.Pruned(mine, now, pcA).Account == mine.Account);
    }

    // ---------- 4. M7 task 2: "Task reminders ring on" (ringOn) ----------
    private static void RingOn()
    {
        Guid phone2 = Guid.Parse("44444444-0000-0000-0000-000000000004");
        var a = new SyncTaskAccountSettings(RingOn: [phone], RingOnStamp: S(5, pcA));
        var b = new SyncTaskAccountSettings(RingOn: [phone2, pcB], RingOnStamp: S(10, pcB));
        SyncTaskAccountSettings ab = TaskAccountSettingsMerge.Merge(a, b, now), ba = TaskAccountSettingsMerge.Merge(b, a, now);
        Check("m7t2/ringOn merge: the newer list wins, both orders", TaskRingDevices.Text(ab.RingOn) == TaskRingDevices.Text([phone]) && J(ab) == J(ba));
        var all = new SyncTaskAccountSettings(RingOn: null, RingOnStamp: S(1, pcB));
        Check("m7t2/ringOn merge: a stamped 'every device' (none) beats an older list, both orders",
            TaskAccountSettingsMerge.Merge(a, all, now).RingOn is null && TaskAccountSettingsMerge.Merge(all, a, now).RingOn is null
            && TaskAccountSettingsMerge.Merge(all, a, now).RingOnStamp == all.RingOnStamp);
        var unstamped = new SyncTaskAccountSettings(RingOn: [phone2]);
        Check("m7t2/ringOn merge: an unstamped list never wins", TaskRingDevices.Text(TaskAccountSettingsMerge.Merge(unstamped, a, now).RingOn) == TaskRingDevices.Text([phone]));
        var tieA = new SyncTaskAccountSettings(RingOn: [phone], RingOnStamp: S(5, pcA));
        var tieB = new SyncTaskAccountSettings(RingOn: [phone2], RingOnStamp: S(5, pcA));
        Check("m7t2/ringOn merge: same time and device -> the value decides, both orders",
            TaskRingDevices.Same(TaskAccountSettingsMerge.Merge(tieA, tieB, now).RingOn, TaskAccountSettingsMerge.Merge(tieB, tieA, now).RingOn));
        var other = new SyncTaskAccountSettings(G(1), S(30, pcA), "me@example.com", S(30, pcA));
        SyncTaskAccountSettings mixed = TaskAccountSettingsMerge.Merge(other, a, now);
        Check("m7t2/ringOn merge: field by field (the view and calendar from one copy, the list from the other)",
            mixed.DefaultViewId == G(1) && mixed.PickedCalendarId == "me@example.com" && TaskRingDevices.Same(mixed.RingOn, [phone]));
        var future = new SyncTaskAccountSettings(RingOn: [phone], RingOnStamp: new TaskFieldStamp(now.AddDays(2), phone));
        Check("m7t2/ringOn merge: a stamp far ahead counts as 2 minutes ahead", TaskAccountSettingsMerge.Merge(future, null, now).RingOnStamp!.At == now + SharedListMerge.FutureLimit);

        var messy = new SyncTaskAccountSettings(RingOn: [phone2, Guid.Empty, phone, phone2], RingOnStamp: S(2, pcA));
        Check("m7t2/ringOn clean: no empty id, no repeats, id order", TaskAccountSettingsMerge.Clean(messy)?.RingOn is { Count: 2 } c && c[0] == phone && c[1] == phone2);
        var tooMany = new SyncTaskAccountSettings(G(1), S(3, pcA), RingOn: Enumerable.Range(1, 65).Select(n => G(100 + n)).ToList(), RingOnStamp: S(2, pcA));
        SyncTaskAccountSettings? cleanedMany = TaskAccountSettingsMerge.Clean(tooMany);
        Check("m7t2/ringOn clean: a list of over 64 ids drops that field (the others stay)", cleanedMany is { RingOn: null, RingOnStamp: null } && cleanedMany.DefaultViewId == G(1));
        Check("m7t2/ringOn clean: an unstamped list is dropped", TaskAccountSettingsMerge.Clean(new SyncTaskAccountSettings(RingOn: [phone])) is { RingOn: null, IsEmpty: true });

        string json = J(a);
        Check("m7t2/ringOn JSON: ids and a stamp only", json == "{\"ringOn\":[\"" + phone.ToString("D") + "\"],\"ringOnStamp\":{\"at\":\"" + J(a.RingOnStamp!.At).Trim('"') + "\",\"by\":\"" + pcA.ToString("D") + "\"}}", json);
        var oldShape = JsonSerializer.Deserialize<OldAccountSettings>(J(new SyncTaskAccountSettings(G(1), S(5, pcA), RingOn: [phone], RingOnStamp: S(5, pcA))), SyncJson.Options);
        Check("m7t2/ringOn old reader: an older app reads the part without the field (unknown member ignored)", oldShape is { DefaultViewId: var ov } && ov == G(1));
        Check("m7t2/ringOn: IsEmpty and EditedAt count the list", !a.IsEmpty && a.EditedAt == now.AddMinutes(-5));

        var edited = TaskAccountSettingsEdits.WithRingOn(null, [phone2, phone], now, pcA);
        Check("m7t2/ringOn edit: stored in id order, stamped now by this device", edited.RingOn is { Count: 2 } && edited.RingOnStamp == new TaskFieldStamp(now, pcA));
        Check("m7t2/ringOn edit: the same devices again change nothing", ReferenceEquals(TaskAccountSettingsEdits.WithRingOn(edited, [phone, phone2], now.AddHours(1), pcB), edited));
        var ahead = new SyncTaskAccountSettings(RingOn: [phone], RingOnStamp: new TaskFieldStamp(now.AddMinutes(1), phone));
        Check("m7t2/ringOn edit: after a stamp ahead it is stamped just after it",
            TaskAccountSettingsEdits.WithRingOn(ahead, null, now, pcA).RingOnStamp!.At == now.AddMinutes(1).AddTicks(1));
        var restored = TaskAccountSettingsEdits.Restored(other, a, now, pcB);
        Check("m7t2/ringOn restore: a backup's list becomes this device's choice now", TaskRingDevices.Same(restored.RingOn, [phone]) && restored.RingOnStamp == new TaskFieldStamp(now, pcB)
            && restored.DefaultViewId == G(1));
        Check("m7t2/ringOn restore: a backup without one keeps the list", ReferenceEquals(TaskAccountSettingsEdits.Restored(edited, other, now, pcB).RingOn, edited.RingOn));
    }

    // ---------- 3. App: migration, service, views, chooser, backups (a throwaway database in the run's temp data folder) ----------
    private static async Task AppServicesAsync()
    {
        string dir = DataDirGuard.NewFolder("account-settings");
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var documents = new SqliteJsonDocumentStore(db, clock);
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), documents, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var taskSettings = new TaskSettingsService(documents, clock, sessions, () => TimeSpan.FromMinutes(10));

        // Old device-local values: a default view in ProductaBuddy's copy only, a picked calendar in the reminder settings.
        await documents.SaveAsync(ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Guarding), TaskSettings.Default);
        await documents.SaveAsync(ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Companion), TaskSettings.Default with { DefaultViewId = TaskView.QuickWinsId });
        await documents.SaveAsync(TaskReminderSettingsService.DocumentKey, TaskReminderSettings.Default with { PickedCalendarId = "me@example.com", Volume = 40 });
        taskSettings.LoadBlocking();
        var reminders = new TaskReminderSettingsService(documents);
        reminders.LoadBlocking();

        var store = new TaskStore(documents, new PlainProtector(), clock) { SelfId = () => pcA };
        var counts = new TaskMigrationCounts(new Dictionary<string, int>(), new Dictionary<string, int>(), new Dictionary<TaskBin, int>(), 0, 0, 0, 0, 0, 0, 0, 0);
        store.ActivateBlocking(new TaskMigrationResult([], [], [], [], new Dictionary<Guid, string>(), counts), new Dictionary<Guid, Guid>());
        var account = new TaskAccountSettingsService(store);
        int changedEvents = 0;
        account.Changed += (_, _) => changedEvents++;

        MethodInfo adopt = typeof(AccountabiliBuddy.App.App).GetMethod("AdoptLegacyTaskSettingsAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task adopting = (Task)adopt.Invoke(null, [account, taskSettings, reminders])!;
        bool inMemoryAtOnce = account.PickedCalendarId == "me@example.com";
        await adopting;
        Check("migration: the old values are the account's (in memory before the first await)", inMemoryAtOnce && account.DefaultViewId == TaskView.QuickWinsId
            && account.PickedCalendarId == "me@example.com" && changedEvents > 0);
        Check("migration: adopted values carry the old-value stamp (older than any choice), this PC's id",
            account.Current.DefaultViewStamp is { } st && st.At == SyncTaskAccountSettings.AdoptedAt && st.By == pcA && account.Current.EditedAt is null);
        Check("migration: the local values are cleared (both modes, reminder settings), the rest kept",
            (await documents.LoadAsync<TaskSettings>(ModeSettings.KeyFor(TaskSettingsService.DocumentKey, GuidanceMode.Companion)))!.DefaultViewId is null
            && (await documents.LoadAsync<TaskReminderSettings>(TaskReminderSettingsService.DocumentKey)) is { PickedCalendarId: null, Volume: 40 });
        Task again = (Task)adopt.Invoke(null, [account, taskSettings, reminders])!;
        await again;
        Check("migration: runs once (nothing left to take over)", taskSettings.LegacyDefaultViewBlocking() is null && reminders.Current.PickedCalendarId is null);

        // A real choice from another device beats the adopted values; an adopted value never replaces a choice.
        var store2 = new TaskStore(documents, new PlainProtector(), clock) { SelfId = () => pcB };
        var lists2 = new TaskLists([], [], [], [], new SyncTaskAccountSettings(G(77), S(600, pcB)));
        TaskLists adopted2 = lists2 with { Account = TaskAccountSettingsEdits.Adopted(lists2.Account, TaskView.DeepWorkId, "other@example.com", pcB) };
        Check("migration: an existing account value is kept; only empty fields are taken over",
            adopted2.Account!.DefaultViewId == G(77) && adopted2.Account.PickedCalendarId == "other@example.com");
        Check("migration: another device's real choice wins over this PC's adopted one (both orders)",
            TaskAccountSettingsMerge.Merge(account.Current, lists2.Account, now).DefaultViewId == G(77)
            && TaskAccountSettingsMerge.Merge(lists2.Account, account.Current, now).DefaultViewId == G(77));
        var seedA = TaskAccountSettingsEdits.Adopted(null, G(11), null, pcA);
        var seedB = TaskAccountSettingsEdits.Adopted(null, G(12), null, pcB);
        Check("migration: two PCs' adopted values settle the same way everywhere",
            TaskAccountSettingsMerge.Merge(seedA, seedB, now).DefaultViewId == TaskAccountSettingsMerge.Merge(seedB, seedA, now).DefaultViewId);

        // The views follow the account's default.
        var views = new TaskViewService(store, taskSettings, account, clock);
        await views.StartAsync();
        Check("views: the Shelf opens with the account's default view", views.ActiveId == TaskView.QuickWinsId);
        TaskView? mine = await views.SaveAsAsync("Mine");
        await views.SetDefaultAsync(mine!.Id);
        Check("views: setting the default is a choice for the account, stamped now by this PC",
            account.DefaultViewId == mine.Id && account.Current.DefaultViewStamp is { } vs && vs.At == now && vs.By == pcA);
        await views.DeleteAsync(mine.Id);
        Check("views: deleting the default view sets the account's default back to Default", account.DefaultViewId is null && account.Current.DefaultViewStamp is not null);
        SyncFile file = store.WithParts(new SyncFile(1, new SyncDeviceCard(pcA, "PC", "pc", "1", now, [], false, new Dictionary<Guid, DateTimeOffset>()), [], [], null, []));
        Check("store: this PC's file carries the account's settings", file.TaskAccountSettings is { PickedCalendarId: "me@example.com" });

        // Kept across a restart.
        var reopened = new TaskStore(documents, new PlainProtector(), clock) { SelfId = () => pcA };
        clock.Now = now.AddMinutes(1);
        await Task.Delay(50);
        bool loaded = reopened.LoadBlocking();
        Check("store: the account's settings are saved and read back", loaded && reopened.Lists.Account?.PickedCalendarId == "me@example.com"
            && reopened.Lists.Account.DefaultViewStamp is not null);

        // Chooser: the account's copy, a backup's, a fresh start.
        clock.Now = now.AddMinutes(10);
        await account.SetPickedCalendarAsync("work@example.com");
        TaskAccountSettingsChoice accountCopy = account.AccountCopy();
        Check("chooser: the account's copy with when it was last chosen", accountCopy is { Origin: TaskAccountSettingsOrigin.Account, PickedCalendarId: "work@example.com", DefaultViewId: null }
            && accountCopy.EditedAt == now.AddMinutes(10) && accountCopy.BackupMadeAt is null);

        var backupAccount = new SyncTaskAccountSettings(TaskView.DeepWorkId, S(60 * 24, phone), "old@example.com", S(60 * 24, phone));
        var backupMade = now.AddDays(-1).AddHours(1);
        JsonElement tasksPart = JsonSerializer.SerializeToElement(new TaskListsExport(null, null, null, null, AccountSettings: backupAccount), SyncJson.Options);
        var content = new BackupContent(backupMade, "0.1.129", false, null, null, null, null, null, null, Kind: "tasks", Tasks: tasksPart);
        TaskAccountSettingsChoice? fromBackup = TaskAccountSettingsService.FromBackup(content);
        Check("chooser: a backup's copy with its time and when the backup was made",
            fromBackup is { Origin: TaskAccountSettingsOrigin.Backup, PickedCalendarId: "old@example.com" } && fromBackup.DefaultViewId == TaskView.DeepWorkId
            && fromBackup.EditedAt == now.AddDays(-1) && fromBackup.BackupMadeAt == backupMade, J(fromBackup));
        var legacyDevice = new Dictionary<string, JsonElement>
        {
            [TaskSettingsService.DocumentKey] = JsonSerializer.SerializeToElement(TaskSettings.Default with { DefaultViewId = TaskView.QuickWinsId }, SyncJson.Options),
        };
        TaskAccountSettingsChoice? fromOld = TaskAccountSettingsService.FromBackup(new BackupContent(backupMade, "0.1.120", false, null, null, null, null, null, null, Kind: "device", Device: legacyDevice));
        Check("chooser: an older backup's device-local default view is offered", fromOld is { Origin: TaskAccountSettingsOrigin.Backup, PickedCalendarId: null, EditedAt: null }
            && fromOld.DefaultViewId == TaskView.QuickWinsId);
        Check("chooser: a backup without either offers nothing",
            TaskAccountSettingsService.FromBackup(new BackupContent(backupMade, "0.1.120", false, null, null, null, null, null, null, Kind: "tasks",
                Tasks: JsonSerializer.SerializeToElement(new TaskListsExport(null, null, null, null), SyncJson.Options))) is null);
        var ringOnly = new SyncTaskAccountSettings(RingOn: [phone], RingOnStamp: S(5, phone));
        Check("m7rev/chooser: a backup holding only Task reminders ring on offers no Tasks view",
            TaskAccountSettingsService.FromBackup(new BackupContent(backupMade, "0.1.130", false, null, null, null, null, null, null, Kind: "tasks",
                Tasks: JsonSerializer.SerializeToElement(new TaskListsExport(null, null, null, null, AccountSettings: ringOnly), SyncJson.Options))) is null);
        var viewAndNewerRing = new SyncTaskAccountSettings(TaskView.DeepWorkId, S(60, phone), RingOn: [phone], RingOnStamp: S(5, phone));
        TaskAccountSettingsChoice? viewTime = TaskAccountSettingsService.FromBackup(new BackupContent(backupMade, "0.1.130", false, null, null, null, null, null, null, Kind: "tasks",
            Tasks: JsonSerializer.SerializeToElement(new TaskListsExport(null, null, null, null, AccountSettings: viewAndNewerRing), SyncJson.Options)));
        Check("m7rev/chooser: a backup's \"chosen\" time is its view's, not a newer ring-on change", viewTime?.EditedAt == now.AddMinutes(-60), J(viewTime));

        clock.Now = now.AddMinutes(20);
        Check("chooser: applying the account's own copy changes nothing", !await account.ApplyAsync(accountCopy));
        await account.ApplyAsync(fromBackup!);
        Check("chooser: applying a backup's copy makes it the account's, stamped now (wins everywhere)",
            account.DefaultViewId == TaskView.DeepWorkId && account.PickedCalendarId == "old@example.com"
            && account.Current.PickedCalendarStamp is { } ps && ps.At == now.AddMinutes(20) && ps.By == pcA
            && TaskAccountSettingsMerge.Merge(account.Current, new SyncTaskAccountSettings(G(3), S(-15, phone), "p@example.com", S(-15, phone)), now.AddMinutes(20)).PickedCalendarId == "old@example.com");
        clock.Now = now.AddMinutes(21);
        await account.ResetAsync();
        Check("chooser: a fresh start: Default view, no picked calendar, both stamped (reach every device)",
            account.DefaultViewId is null && account.PickedCalendarId is null && account.Current.DefaultViewStamp?.At == now.AddMinutes(21)
            && account.Current.PickedCalendarStamp?.At == now.AddMinutes(21) && TaskAccountSettingsService.Fresh.Origin == TaskAccountSettingsOrigin.Fresh);

        // Backups: merge keeps the newest; restore makes the backup's this PC's choice now.
        clock.Now = now.AddMinutes(30);
        await account.ImportAsync(backupAccount, restore: false);
        Check("backup merge: the account's newer choice stays", account.PickedCalendarId is null && account.DefaultViewId is null);
        await account.ImportAsync(backupAccount, restore: true);
        Check("backup restore: through the service, the backup's choice now (wins over later edits)",
            account.PickedCalendarId == "old@example.com" && account.DefaultViewId == TaskView.DeepWorkId && account.Current.PickedCalendarStamp?.At == now.AddMinutes(30));
        string exportJson = J(new TaskListsExport(null, null, null, null, AccountSettings: account.Current));
        Check("backup: the task-list kind carries the part (ids and stamps, no other text)", exportJson.Contains("\"accountSettings\"") && exportJson.Contains("old@example.com"));
        Check("registry: tasks.account is a task-list document", DeviceSettingsRegistry.TaskKeys.Contains(TaskStore.AccountKey)
            && DeviceSettingsRegistry.Unclassified([TaskStore.AccountKey]).Count == 0);

        // M7 task 2: the service's ring-on list (a stamped choice through the task list, Changed raised).
        int before = changedEvents;
        Check("m7t2/ringOn service: set through the task list, Changed raised", await account.SetRingOnAsync([phone]) && TaskRingDevices.Same(account.RingOn, [phone])
            && changedEvents > before && store.Lists.Account?.RingOnStamp?.By == pcA);
        Check("m7t2/ringOn service: every device again (none)", await account.SetRingOnAsync(null) && account.RingOn is null && account.Current.RingOnStamp is not null);

        // Store inactive: the service reads nothing and changes nothing.
        var inactive = new TaskAccountSettingsService(new TaskStore(documents, new PlainProtector(), clock));
        Check("service: with the task list not in use, empty and no change", inactive.Current.IsEmpty && !await inactive.SetDefaultViewAsync(G(1)));
    }

    /// <summary>An older app's view of the account part: the members it knew, nothing about ringOn.</summary>
    private sealed record OldAccountSettings(Guid? DefaultViewId = null, TaskFieldStamp? DefaultViewStamp = null, string? PickedCalendarId = null, TaskFieldStamp? PickedCalendarStamp = null);

    /// <summary>An older app's view of a sync file: the members it knew (here a few), nothing about the new part.</summary>
    private sealed record OldReaderFile(int FormatVersion, SyncDeviceCard Device, IReadOnlyList<SyncSession> Sessions, IReadOnlyList<SyncTaskItem>? Tasks = null);
}
