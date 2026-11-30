using AccountabiliBuddy.App.Services.Backup;
using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.Platform.Windows.Security;
using System.Reflection;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Labels;

/// <summary>
/// LB1a (PC, ADR 89): the PC's task store keeps device-only labels and the tag scopes (sealed, through a restart), a received file carries
/// them in and an older file without the part leaves them alone, an unrelated change and a restart never rewrite a label's device list (a
/// removed or not-yet-seen device writes nothing), the file the PC writes carries them, the receipt counts the part with "tasks", the kept
/// copy and the QR file drop it, and a backup holds the scopes and the labels' lists. Names start with "lb1a/pc: ". Temp databases only.
/// </summary>
internal static class DeviceOnlyLabelStoreChecks
{
    private static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
    private static readonly Guid Gone = Guid.Parse("dddddddd-0000-0000-0000-00000000000d");

    private sealed class World : IDisposable
    {
        public required string Dir { get; init; }
        public required Clock Clock { get; init; }
        public required SqliteJsonDocumentStore Docs { get; init; }
        public required TaskStore Store { get; set; }
        public required LocalDatabase Db { get; init; }

        public void Dispose()
        {
        }
    }

    private static TaskStore OpenStore(SqliteJsonDocumentStore docs, Clock clock, Guid self, bool migrate)
    {
        var store = new TaskStore(docs, new DpapiDataProtector(), clock) { SelfId = () => self };
        if (migrate)
        {
            store.ActivateBlocking(
                TaskMigration.Run(new TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
                new Dictionary<Guid, Guid>());
        }
        else if (!store.LoadBlocking())
        {
            throw new InvalidOperationException("the task list can't be read again");
        }

        return store;
    }

    private static string Text(IEnumerable<Guid>? ids) => ids is null ? "shared" : string.Join(",", ids.Select(id => id.ToString("D")[..1]));

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("lb1a/pc: " + name, ok, detail);
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock(now);
        string dir = DataDirGuard.NewFolder("lb1a");
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        TaskStore store = OpenStore(docs, clock, Pc, migrate: true);

        TaskLabel work = new(TaskLabel.IdFor("Work"), "Work", "#2F6BEA", 1, now.AddMinutes(-100));
        TaskLabel secret = new(TaskLabel.IdFor("Secret"), "Secret", "#E0322C", 2, now.AddMinutes(-100), OnlyOn: [Phone], OnlyOnStamp: new TaskFieldStamp(now.AddMinutes(-100), Phone));
        SyncTagScope scope = new(TaskScopes.TagIdFor("private"), "private", [Phone], now.AddMinutes(-100));
        var card = new SyncDeviceCard(Phone, "Phone", SyncDeviceCard.KindPhone, "0.1.77", now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        SyncFile Theirs(IReadOnlyList<SyncTagScope>? scopes, bool tasks = true) =>
            new(SyncFile.CurrentFormatVersion, card, [], [], null, [], Tasks: tasks ? [] : null, Labels: tasks ? [new SyncTaskLabel(work), new SyncTaskLabel(secret)] : null, Views: tasks ? [] : null, TaskLog: tasks ? [] : null, TagScopes: scopes);

        // ---- a received file brings the device-only label and the scope in; they are kept sealed and survive a restart
        clock.Now = now.AddMinutes(1);
        bool changed = await store.MergeFileAsync(Theirs([scope]));
        Check("a received file brings the device-only label and the tag scope in", changed && store.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOn!.SequenceEqual([Phone]) && store.Lists.TagScopes!.Single().Name == "private",
            $"{changed} {Text(store.Lists.Labels.FirstOrDefault(item => item.Label.Id == secret.Id)?.Label.OnlyOn)}");
        await Task.Delay(100);
        TaskStore reopened = OpenStore(docs, clock, Pc, migrate: false);
        Check("they are stored: a restart still has the label's list (with its stamp) and the scope",
            reopened.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label is { OnlyOnStamp: { } stamp } l && stamp.By == Phone && Text(l.OnlyOn) == "b"
            && reopened.Lists.TagScopes!.Single() is { Name: "private" } s && Text(s.OnlyOn) == "b", "");
        string stored = (await docs.LoadAsync<JsonElement>(TaskStore.TagScopesKey)).GetRawText();
        Check("the scope document is sealed (no tag name in the clear)", !stored.Contains("private", StringComparison.Ordinal) && stored.Contains("data", StringComparison.Ordinal), stored.Length > 80 ? stored[..80] : stored);
        store = reopened;

        // ---- a change here and a restart never rewrite the device list of a device that isn't in the group
        clock.Now = now.AddMinutes(2);
        await store.ChangeAsync(null, (lists, self, at) => TaskLabelEdits.Add(lists, "Home", null, at, self, out _));
        await Task.Delay(100);
        store = OpenStore(docs, clock, Pc, migrate: false);
        Check("an unrelated change and a restart leave a not-yet-seen or removed device's list as it was (removal writes nothing)",
            Text(store.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOn) == "b" && store.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOnStamp!.At == now.AddMinutes(-100)
            && Text(store.Lists.TagScopes!.Single().OnlyOn) == "b", "");

        // ---- an older file (no part) leaves the scopes alone
        clock.Now = now.AddMinutes(3);
        await store.MergeFileAsync(Theirs(null));
        Check("an older file without the part leaves the scopes alone", store.Lists.TagScopes is { Count: 1 } && store.Lists.TagScopes[0].DeletedAt is null);
        await store.MergeFileAsync(Theirs(null, tasks: false));
        Check("a file with no task parts at all changes nothing", store.Lists.TagScopes is { Count: 1 });

        // ---- the device-only choices made here (what the pickers will call) sync like any edit
        clock.Now = now.AddMinutes(4);
        Guid? homeId = null;
        await store.ChangeAsync(null, (lists, self, at) =>
        {
            TaskLists made = TaskLabelEdits.Add(lists, "Errands", null, at, self, out homeId, onlyOnThisDevice: true);
            return made with { TagScopes = TagScopeEdits.SetScope(made.TagScopes, "gym", true, at, self) };
        });
        TaskLabel errands = store.Lists.Labels.Single(item => item.Label.Id == homeId).Label;
        Check("a device-only label and tag made here list this PC", Text(errands.OnlyOn) == "a" && errands.OnlyOnStamp!.By == Pc && store.Lists.TagScopes!.Any(item => item.Name == "gym" && Text(item.OnlyOn) == "a"));
        clock.Now = now.AddMinutes(5);
        await store.ChangeAsync(null, (lists, self, at) => TaskLabelEdits.SetOnlyOn(lists, secret.Id, TaskLabelEdits.Joined(lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOn, self), at, self));
        Check("joining another device's label adds this PC to its list", Text(store.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOn) == "a,b");

        // ---- the file this PC writes
        SyncFile own = store.WithParts(new SyncFile(SyncFile.CurrentFormatVersion, card with { DeviceId = Pc, Name = "PC", Kind = SyncDeviceCard.KindPc }, [], [], null, []));
        Check("this PC's file carries the scopes and the labels' lists", own.TagScopes is { Count: 2 } && own.Labels!.Any(item => item.Label.Id == errands.Id && Text(item.Label.OnlyOn) == "a"));
        SyncFile qr = SyncFileBuilder.ForQr(own, TimeZoneInfo.Utc);
        Check("qr: this PC's QR file carries neither the scopes nor the labels", qr.TagScopes is null && qr.Labels is null && !JsonSerializer.Serialize(qr, SyncJson.Options).Contains("gym", StringComparison.Ordinal));
        Check("kept copy: SyncCoordinator.KeptCopy drops the part (and the labels)", SyncCoordinator.KeptCopy(own, null) is { TagScopes: null, Labels: null });

        // ---- the receipt counts the part with "tasks"
        var sessions = new SessionController(new SessionEngine(clock), new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock), clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sleep = new SleepSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        var dayBar = new DayBarSettingsService(docs);
        var daily = new GoalService(docs);
        daily.LoadBlocking();
        var received = new ReceivedDevicesService(docs, clock);
        var identity = new SyncIdentityService(docs, protector, received);
        identity.LoadBlocking();
        await identity.CreateGroupAsync();
        var editTimes = new SyncEditTimesService(config, sleep, dayBar, daily, docs, clock);
        editTimes.LoadBlocking();
        var coordinator = new SyncCoordinator(sessions, config, new SqliteActivityLog(db, protector), new OmittedSessionsService(docs), new DeletedUsageService(docs), new PrivacySettingsService(docs), sleep, dayBar, daily, docs, new SyncSettingsService(docs, protector), identity, received, editTimes)
        {
            RunInline = true,
            ShareTaskLists = () => true,
        };
        coordinator.LoadBlocking();
        MethodInfo receive = typeof(SyncCoordinator).GetMethod("ReceiveSharedListsAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Task<IReadOnlyDictionary<string, string>> Receive(SyncFile file) => (Task<IReadOnlyDictionary<string, string>>)receive.Invoke(coordinator, [file])!;
        SyncFile onlyScopes = Theirs([scope], tasks: false);
        Check("receipt: a file whose only task part is the scopes is refused while the task model isn't wired (it counts as a task part)", (await Receive(onlyScopes))["tasks"] == SyncReceiptParts.Refused);
        coordinator.MergeTaskModel = store.MergeFileAsync;
        Check("receipt: and taken when it is wired", (await Receive(onlyScopes))["tasks"] == SyncReceiptParts.Taken);
        Check("receipt: a file with none of the task parts is absent", (await Receive(Theirs(null, tasks: false)))["tasks"] == SyncReceiptParts.Absent);

        // ---- a backup holds the scopes and the labels' lists
        var tasksService = new SessionTasksService(docs, protector, sessions, clock);
        tasksService.LoadBlocking();
        tasksService.UseTaskStore(store);
        TaskListsAccess access = BackupAccess.Tasks(tasksService, new ComebackStore(docs, protector, clock), new LaterStore(docs, protector, clock), clock, store);
        JsonElement exported = access.Export(false);
        TaskListsExport? export = exported.Deserialize<TaskListsExport>(SyncJson.Options);
        Check("backup: the export holds the scopes and the labels with their device lists", export?.TagScopes is { Count: 2 } && export.Labels!.Any(item => item.Label.Id == secret.Id && Text(item.Label.OnlyOn) == "a,b"));

        string dir2 = DataDirGuard.NewFolder("lb1a-restore");
        var db2 = new LocalDatabase(dir2);
        var docs2 = new SqliteJsonDocumentStore(db2, clock);
        TaskStore fresh = OpenStore(docs2, clock, Pc, migrate: true);
        var sessions2 = new SessionController(new SessionEngine(clock), new ConfigurationService(new SqliteProfileStore(db2, clock), docs2, clock), clock);
        var tasks2 = new SessionTasksService(docs2, protector, sessions2, clock);
        tasks2.LoadBlocking();
        tasks2.UseTaskStore(fresh);
        TaskListsAccess access2 = BackupAccess.Tasks(tasks2, new ComebackStore(docs2, protector, clock), new LaterStore(docs2, protector, clock), clock, fresh);
        clock.Now = now.AddMinutes(30);
        await access2.Import(exported, true);
        Check("backup: a restore brings the scopes (live ones stamped now) and the labels' lists back",
            fresh.Lists.TagScopes is { Count: 2 } restored && restored.All(item => item.EditedAt == now.AddMinutes(30)) && Text(fresh.Lists.Labels.Single(item => item.Label.Id == secret.Id).Label.OnlyOn) == "a,b");
        await access2.Import(JsonSerializer.SerializeToElement(export! with { TagScopes = null }, SyncJson.Options), false);
        Check("backup: an older backup without the part leaves the scopes alone", fresh.Lists.TagScopes is { Count: 2 });

        // ---- finding 6: a restore on a reinstalled device (a new id) swaps the backup's device for itself
        string dir3 = DataDirGuard.NewFolder("lb1a-reinstall");
        var db3 = new LocalDatabase(dir3);
        var docs3 = new SqliteJsonDocumentStore(db3, clock);
        TaskStore reinstalled = OpenStore(docs3, clock, Phone, migrate: true);
        var sessions3 = new SessionController(new SessionEngine(clock), new ConfigurationService(new SqliteProfileStore(db3, clock), docs3, clock), clock);
        var tasks3 = new SessionTasksService(docs3, protector, sessions3, clock);
        tasks3.LoadBlocking();
        tasks3.UseTaskStore(reinstalled);
        TaskListsAccess access3 = BackupAccess.Tasks(tasks3, new ComebackStore(docs3, protector, clock), new LaterStore(docs3, protector, clock), clock, reinstalled);
        Check("backup: the export names the device that wrote it", export?.Device == Pc);
        clock.Now = now.AddMinutes(40);
        await access3.Import(exported, true);
        TaskLabel? mine = reinstalled.Lists.Labels.Select(item => item.Label).FirstOrDefault(label => label.Id == errands.Id);
        Check("backup: a restore on a reinstalled device sees the labels and tags it made (the backup's device swapped for this one, stamped now)",
            mine is { } own3 && Text(own3.OnlyOn) == "b" && own3.OnlyOnStamp == new TaskFieldStamp(now.AddMinutes(40), Phone) && TaskScopes.LabelVisible(own3, Phone, null)
            && reinstalled.Lists.TagScopes!.Single(item => item.Name == "gym") is { } gym && Text(gym.OnlyOn) == "b" && TaskScopes.TagVisible("gym", reinstalled.Lists.TagScopes, Phone, null), Text(mine?.OnlyOn));

        // ---- an unreadable tag-scope document is set aside, not overwritten by the next save
        string dir4 = DataDirGuard.NewFolder("lb1a-unreadable");
        var db4 = new LocalDatabase(dir4);
        var docs4 = new SqliteJsonDocumentStore(db4, clock);
        TaskStore healthy = OpenStore(docs4, clock, Pc, migrate: true);
        await healthy.ChangeAsync(null, (lists, self, at) => lists with { TagScopes = TagScopeEdits.SetScope(lists.TagScopes, "gym", true, at, self) });
        await Task.Delay(100);
        JsonElement damaged = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["data"] = "@@ not a sealed document @@" });
        await docs4.SaveAsync(TaskStore.TagScopesKey, damaged);
        TaskStore afterDamage = OpenStore(docs4, clock, Pc, migrate: false);
        await afterDamage.ChangeAsync(null, (lists, self, at) => TaskLabelEdits.Add(lists, "Home", null, at, self, out _));
        await Task.Delay(100);
        JsonElement aside = await docs4.LoadAsync<JsonElement>(TaskStore.UnreadableTagScopesKey);
        JsonElement now4 = await docs4.LoadAsync<JsonElement>(TaskStore.TagScopesKey);
        Check("an unreadable tag-scope document is set aside (kept as it was under its own key) and the next save doesn't overwrite it",
            afterDamage.Lists.TagScopes is null && aside.ValueKind == JsonValueKind.Object && aside.GetRawText().Contains("@@ not a sealed document @@", StringComparison.Ordinal) && !now4.GetRawText().Contains("@@", StringComparison.Ordinal),
            aside.ValueKind + " " + now4.GetRawText().Length);
        TaskScopes.Clean([scope]);
    }
}
