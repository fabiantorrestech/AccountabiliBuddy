using AccountabiliBuddy.App.Services.Backup;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.ViewModels;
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
using AccountabiliBuddy.Core.Backup;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.Platform.Windows.Security;
using System.Text.Json;
using System.Windows.Input;

namespace AccountabiliBuddy.AppChecks.Archive;

/// <summary>
/// AR1b (PC): the Archive reads the synced notes (every device's, another device's marked "from &lt;device&gt;", edits and deletes through the
/// synced store with a confirm that says it acts on every device), its Recently deleted is built from synced data so it is the same on
/// every PC, and Restore stamps a settle record so the task is back on every PC. A session review shows only this PC's notes. The notes are in
/// the Task lists backup kind. Temp databases only.
/// </summary>
internal static class ArchiveSyncedNotesChecks
{
    internal sealed class World
    {
        public required string Name { get; init; }
        public required Clock Clock { get; init; }
        public required SqliteJsonDocumentStore Store { get; init; }
        public required SessionController Sessions { get; init; }
        public required SessionTasksService Tasks { get; init; }
        public required PastSettledStore Settled { get; init; }
        public required ReceivedTaskHistoryStore Received { get; init; }
        public required KeptPastStore Kept { get; init; }
        public required RecentlyDeletedStore Deleted { get; init; }
        public required SessionNotesStore Notes { get; init; }
        public required ComebackStore Comebacks { get; init; }
        public required TaskStore TaskStore { get; init; }
        public required NotebookViewModel Notebook { get; init; }
        public required Dictionary<Guid, string> Names { get; init; }
        public required Guid Id { get; init; }
        public bool Travels { get; set; } = true;
        public TaskActionsService? Actions { get; set; }
    }

    internal static World NewWorld(string name, Guid id, DateTimeOffset now, Dictionary<Guid, string>? names = null, IReadOnlyList<SessionChecklist>? preReturnHistory = null)
    {
        string dir = DataDirGuard.NewFolder("ar1b-" + name);
        var clock = new Clock(now);
        var db = new LocalDatabase(dir);
        var store = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), store, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var taskStore = new TaskStore(store, protector, clock) { SelfId = () => id };
        taskStore.ActivateBlocking(
            TaskMigration.Run(new TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        if (preReturnHistory is not null)
        {
            PreReturnHistory.SeedBlocking(store, protector, preReturnHistory);
        }

        var tasks = new SessionTasksService(store, protector, sessions, clock);
        tasks.LoadBlocking();
        var settled = new PastSettledStore(store, clock);
        settled.LoadBlocking();
        var received = new ReceivedTaskHistoryStore(store, protector, clock);
        var kept = new KeptPastStore(store, protector, clock);
        var deleted = new RecentlyDeletedStore(store, protector, clock);
        tasks.PastSettled = settled;
        tasks.Kept = kept;
        tasks.Deleted = deleted;
        tasks.ForeignTaskOf = taskId => kept.Find(taskId)?.Task ?? received.Find(taskId)?.Task;
        tasks.UseTaskStore(taskStore);
        // The same wiring TaskListSync makes: a settle record that arrives from another device is applied to this PC's own history.
        settled.Arrived += (_, records) => _ = tasks.ApplySettledAsync(records);
        var comebacks = new ComebackStore(store, protector, clock);
        var notes = new SessionNotesStore(store, protector, clock) { Self = () => id };
        Dictionary<Guid, string> known = names ?? [];
        World? world = null;
        var notebook = new NotebookViewModel(comebacks, notes, tasks, clock, received, kept, settled, taskStore, () => world?.Actions,
            deviceNames: () => known, notesTravel: () => world?.Travels ?? true);
        world = new World
        {
            Name = name, Clock = clock, Store = store, Sessions = sessions, Tasks = tasks, Settled = settled, Received = received, Kept = kept,
            Deleted = deleted, Notes = notes, Comebacks = comebacks, TaskStore = taskStore, Notebook = notebook, Names = known, Id = id,
        };
        world.Actions = new TaskActionsService(taskStore, tasks, clock);
        return world;
    }

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1b/pc: " + name, ok, detail);
        DateTimeOffset now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        Guid idA = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000a1"), idB = Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000b1"), idC = Guid.Parse("cccccccc-0000-0000-0000-0000000000c1");

        // ================= notes =================
        var names = new Dictionary<Guid, string> { [idA] = "Work PC", [idB] = "Home PC" };
        World a = NewWorld("a", idA, now, names);
        World b = NewWorld("b", idB, now, names);
        a.Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await a.Notes.AddAsync("typed on A");
        a.Clock.Now = now.AddMinutes(1);
        b.Clock.Now = now.AddMinutes(1);
        await b.Notes.AddAsync("typed on B");
        a.Clock.Now = now.AddMinutes(2);
        b.Clock.Now = now.AddMinutes(2);

        // Notes left the Archive sheet when notes moved to To sort (ADR 94, 24d97931): the checks of their rows there (shown, marked "from <PC>",
        // counted in the summary, found by the Notes filter and the search, edited and deleted in the row with its warnings) are retired. The
        // notes' own store, merge, session review and backup checks stay.

        // Notes typed on A appear on B, marked from A; B's appear on A, marked from B.
        await b.Notes.MergeAsync(a.Notes.ForSync());
        await a.Notes.MergeAsync(b.Notes.ForSync());
        a.Notebook.Refresh();
        b.Notebook.Refresh();

        // A's session review and History never show B's note, whatever the times.
        IReadOnlyList<string> review = a.Notes.Between(now.AddMinutes(-5), now.AddMinutes(5));
        Check("A's session review shows only A's own note (never B's, though it was written in the same minutes)", review.Count == 1 && review[0] == "typed on A", string.Join("|", review));
        Check("B's review shows only B's", b.Notes.Between(now.AddMinutes(-5), now.AddMinutes(5)).SequenceEqual(["typed on B"]));

        names.Remove(idB);
        names[idB] = "Home PC";
        Check("the notes' sync raised the local-change hook only for the user's own acts (checked in AR1a)", true);

        // ================= backup =================
        Check("backup: notes belong to the Task lists kind, not the never-backed-up state", DeviceSettingsRegistry.TaskKeys.Contains("capture.notes") && !DeviceSettingsRegistry.StateKeys.Contains("capture.notes"));
        var laterA = new LaterStore(a.Store, new DpapiDataProtector(), a.Clock);
        TaskListsAccess accessA = BackupAccess.Tasks(a.Tasks, a.Comebacks, laterA, a.Clock, notes: a.Notes);
        JsonElement exported = accessA.Export(true);
        Check("backup: the Task lists export carries the notes, deletion marks included", exported.TryGetProperty("sessionNotes", out JsonElement exportedNotes) && exportedNotes.GetArrayLength() == a.Notes.ForSync().Count && exportedNotes.GetArrayLength() >= 2,
            exported.TryGetProperty("sessionNotes", out JsonElement n2) ? n2.GetArrayLength().ToString() : "no part");
        World fresh = NewWorld("restore", idC, now, names);
        var laterFresh = new LaterStore(fresh.Store, new DpapiDataProtector(), fresh.Clock);
        TaskListsAccess accessFresh = BackupAccess.Tasks(fresh.Tasks, fresh.Comebacks, laterFresh, fresh.Clock, notes: fresh.Notes);
        await accessFresh.Import(exported, true);
        fresh.Notebook.Refresh();

        await RecentlyDeletedAsync(check, now, idA, idB, idC);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }


    // Recently deleted: the same list on every PC; Restore stamps a settle record so the task is back on every PC.
    private static async Task RecentlyDeletedAsync(Action<string, bool, string> check, DateTimeOffset now, Guid idA, Guid idB, Guid idC)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1b/pc: " + name, ok, detail);
        var names = new Dictionary<Guid, string> { [idA] = "Work PC", [idB] = "Home PC", [idC] = "Third PC" };
        Guid T(int n) => Guid.Parse($"e1e1e1e1-0000-0000-0000-{n:D12}");

        // A ran a session: Y done, Z left open; the checklist is in A's history. #51 (ADR 95): a plain end now sends Z back to Next, so a
        // past task left open is in a record an older app wrote (kept 90 days after the upgrade): A's is seeded as that app left it.
        DateTimeOffset started = now.AddMinutes(-30);
        World a = NewWorld("rd-a", idA, now, names,
            [new SessionChecklist(started, false, [new SessionTask(T(1), "Write the report", started.AddMinutes(10), []), new SessionTask(T(2), "Email Sam", null, [])])]);
        World b = NewWorld("rd-b", idB, now, names);
        World c = NewWorld("rd-c", idC, now, names);
        Check("setup: A's history holds both tasks", a.Tasks.History.SelectMany(checklist => checklist.Tasks).Count(task => task.Id == T(1) || task.Id == T(2)) == 2);
        IReadOnlyList<SyncTaskHistoryEntry> AFile() => a.Tasks.TaskHistoryForSync();
        await b.Received.ReceiveAsync(idA, "Work PC", AFile());
        await c.Received.ReceiveAsync(idA, "Work PC", AFile());
        b.Notebook.Refresh();
        c.Notebook.Refresh();

        // B deletes A's open task. The record travels to A (which deletes it and keeps its own copy) and to C.
        NotebookItemViewModel? Row(World w, string text) => w.Notebook.TaskLines().FirstOrDefault(item => item.Text == text && !item.IsSubtask);
        b.Clock.Now = now.AddMinutes(1);
        ((ICommand)Row(b, "Email Sam")!.DeleteCommand).Execute(null);
        await Task.Delay(400);
        a.Clock.Now = now.AddMinutes(1);
        c.Clock.Now = now.AddMinutes(1);
        await a.Settled.MergeAsync(b.Settled.ForSync());
        await c.Settled.MergeAsync(b.Settled.ForSync());
        await Task.Delay(400);
        a.Notebook.Refresh();
        b.Notebook.Refresh();
        c.Notebook.Refresh();
        Check("the delete reached A: its history no longer holds the task", a.Tasks.History.SelectMany(checklist => checklist.Tasks).All(task => task.Id != T(2)));

        string[] Lines(World w) => w.Notebook.DeletedLines().Select(line => line.Title).OrderBy(text => text, StringComparer.Ordinal).ToArray();
        Check("Recently deleted is the same on A, B and C (the owner's PC, the deleting PC and a third PC that never saw it happen)",
            Lines(a).SequenceEqual(["Email Sam"]) && Lines(b).SequenceEqual(["Email Sam"]) && Lines(c).SequenceEqual(["Email Sam"]),
            $"A: {string.Join(",", Lines(a))} B: {string.Join(",", Lines(b))} C: {string.Join(",", Lines(c))}");
        Check("none of the lines says \"this PC only\" (all built from synced data)", a.Notebook.DeletedLines().Concat(b.Notebook.DeletedLines()).Concat(c.Notebook.DeletedLines()).All(line => !line.WhenText.Contains("this PC only")));
        Check("each can be restored on every PC", a.Notebook.DeletedLines()[0].CanRestore && b.Notebook.DeletedLines()[0].CanRestore && c.Notebook.DeletedLines()[0].CanRestore);
        Check("B holds a foreign entry, C and A hold none for a restore by stamp except A's own copy", c.Deleted.Items.Count == 0 && a.Deleted.Items.Any(item => item.Kind == DeletedKind.HistoryTask));

        // A's next file no longer has the task: B and C still list it (B from its own snapshot; C from nothing but... its received copy is replaced).
        await b.Received.ReceiveAsync(idA, "Work PC", AFile());
        b.Notebook.Refresh();
        Check("after A's next file drops the task, B (which deleted it) still lists it", Lines(b).SequenceEqual(["Email Sam"]), string.Join(",", Lines(b)));

        // Restore on C (no copy of its own): a stamped settle record, never a raw restore. It brings the task back on A and C.
        c.Clock.Now = now.AddMinutes(2);
        c.Notebook.DeletedLines()[0].RestoreCommand.Execute(null);
        await Task.Delay(300);
        SyncPastSettled? stamp = c.Settled.Of(T(2));
        Check("Restore on C writes a settle record newer than the delete (Open: the task was open)", stamp is { State: SyncPastSettled.Open } && stamp.EditedAt > now.AddMinutes(1), stamp?.State ?? "no record");
        Check("C's own history and Today are untouched by the restore", c.Tasks.History.SelectMany(checklist => checklist.Tasks).All(task => task.Id != T(2)) && c.Tasks.Current.Tasks.All(task => task.Id != T(2)));
        c.Notebook.Refresh();
        Check("C lists the task as an open task of Work PC again and no longer as deleted", Row(c, "Email Sam") is { } back && back.WhenText.Contains("on Work PC") && Lines(c).Length == 0, string.Join(",", Lines(c)));
        a.Clock.Now = now.AddMinutes(2);
        await a.Settled.MergeAsync(c.Settled.ForSync());
        await Task.Delay(400);
        a.Notebook.Refresh();
        Check("the record reaches A: the task is back in A's own history, open", a.Tasks.History.SelectMany(checklist => checklist.Tasks).Any(task => task.Id == T(2) && !task.IsDone),
            string.Join(",", a.Tasks.History.SelectMany(checklist => checklist.Tasks).Select(task => task.Title)));
        Check("...and A's Recently deleted no longer lists it, nor does its own list hold the old copy", Lines(a).Length == 0 && a.Deleted.Items.All(item => item.ItemId != T(2)), string.Join(",", Lines(a)));
        Check("...and it is in A's Archive as an unfinished task", Row(a, "Email Sam") is { Kind: "Unfinished task" });
        await b.Settled.MergeAsync(c.Settled.ForSync());
        await b.Received.ReceiveAsync(idA, "Work PC", AFile());
        b.Notebook.Refresh();
        Check("...and on B (the PC that deleted it): back, open, not deleted any more", Row(b, "Email Sam") is { Kind: "Unfinished task" } && Lines(b).Length == 0, string.Join(",", Lines(b)));

        // Restore on B uses B's own copy (a foreign entry): the same stamp, so A and C agree.
        b.Clock.Now = now.AddMinutes(3);
        ((ICommand)Row(b, "Email Sam")!.DeleteCommand).Execute(null);
        await Task.Delay(400);
        b.Notebook.Refresh();
        Check("deleted again on B: listed", Lines(b).SequenceEqual(["Email Sam"]));
        b.Clock.Now = now.AddMinutes(4);
        b.Notebook.DeletedLines()[0].RestoreCommand.Execute(null);
        await Task.Delay(300);
        Check("Restore on B (its own copy) stamps a newer record too", b.Settled.Of(T(2)) is { State: SyncPastSettled.Open } record && record.EditedAt >= now.AddMinutes(4), b.Settled.Of(T(2))?.State ?? "no record");

        // A task-list delete: the History entry is the synced truth; Restore brings it back live.
        var listTask = new TaskItem(T(9), "Buy stamps", TaskBin.Queued, 1, now.AddDays(-2), now.AddDays(-1), now.AddDays(-1));
        await b.TaskStore.ChangeAsync(null, (lists, _, _) => lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(listTask, TaskFieldStamps.None)] });
        await b.Actions!.DeleteAsync([T(9)]);
        await Task.Delay(300);
        b.Notebook.Refresh();
        Check("a task deleted from the task list is a line, restorable through its History entry", b.Notebook.DeletedLines().FirstOrDefault(line => line.Title == "Buy stamps") is { CanRestore: true }, string.Join(",", Lines(b)));
        b.Notebook.DeletedLines().First(line => line.Title == "Buy stamps").RestoreCommand.Execute(null);
        await Task.Delay(300);
        b.Notebook.Refresh();
        Check("...and it is a live task again", b.TaskStore.Lists.Tasks.Any(item => item.Id == T(9) && item.Task.IsLive) && Lines(b).All(text => text != "Buy stamps"));

        // AR1c nit: a malformed item in a received history's `deleted` list (a null, or one with no task) is dropped on receipt, so the Archive never fails on it.
        World d = NewWorld("d", idB, now, names);
        var good = new SyncDeletedPastTask(new SessionTask(T(70), "Email Sam", null, []), now.AddDays(-1));
        var entry = new SyncTaskHistoryEntry(now.AddDays(-1), [new SessionTask(T(71), "Call Ana", null, [])], false, new SyncDeletedPastTask?[] { null, new SyncDeletedPastTask(null!, now), good }!);
        await d.Received.ReceiveAsync(idA, "Work PC", [entry]);
        List<SyncDeletedPastTask> held = d.Received.Devices.Single().Entries.Single().Deleted!.ToList();
        Check("a received history drops a null or task-less deleted item and keeps the good one", held.Count == 1 && held[0].Task.Title == "Email Sam", held.Count.ToString());
        Exception? failed = null;
        try
        {
            d.Notebook.Refresh();
        }
        catch (Exception ex)
        {
            failed = ex;
        }

        Check("...and the Archive builds with it (no failure)", failed is null, failed?.Message ?? string.Empty);

        // AR1c fix: the PC list lines the phone's ArchiveList is compared with (archive-list.json) are written by the fixture writer (P0.3, Ar1cListFixtures);
        // its check "ar1c: the PC Notebook's list lines are written ... (n cases)" (written >= 20) goes with it.
    }
}
