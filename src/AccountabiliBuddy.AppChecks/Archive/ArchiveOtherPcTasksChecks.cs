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
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.Platform.Windows.Security;

namespace AccountabiliBuddy.AppChecks.Archive;

/// <summary>
/// AR1-fix (PC): the Archive (NotebookViewModel) shows the other PCs' tasks "on &lt;PC&gt;", a tick made here shows at once through the
/// settle record, a delete made here is listed in Recently deleted (and stays there after the other PC's next file), a task finished
/// in the one task list is in Done, and a received row offers no rename or step edits. Temp databases only.
/// </summary>
internal static class ArchiveOtherPcTasksChecks
{
    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1fix/pc: " + name, ok, detail);
        string dir = DataDirGuard.NewFolder("ar1fix");
        var clock = new Clock(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        var db = new LocalDatabase(dir);
        var store = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), store, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        Guid self = Guid.Parse("22222222-0000-0000-0000-000000000b00");
        Guid pcA = Guid.Parse("11111111-0000-0000-0000-000000000a00");
        var taskStore = new TaskStore(store, protector, clock) { SelfId = () => self };
        taskStore.ActivateBlocking(
            TaskMigration.Run(new TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var tasks = new SessionTasksService(store, protector, sessions, clock);
        tasks.LoadBlocking();
        var settled = new PastSettledStore(store, clock);
        var received = new ReceivedTaskHistoryStore(store, protector, clock);
        var kept = new KeptPastStore(store, protector, clock);
        var deleted = new RecentlyDeletedStore(store, protector, clock);
        tasks.PastSettled = settled;
        tasks.Kept = kept;
        tasks.Deleted = deleted;
        tasks.ForeignTaskOf = id => kept.Find(id)?.Task ?? received.Find(id)?.Task;
        tasks.UseTaskStore(taskStore);
        var comebacks = new ComebackStore(store, protector, clock);
        var notes = new SessionNotesStore(store, protector, clock);
        var notebook = new NotebookViewModel(comebacks, notes, tasks, clock, received, kept, settled, taskStore, () => null);

        Guid Id(int n) => Guid.Parse($"a1a1a1a1-0000-0000-0000-{n:D12}");
        DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        SyncTaskHistoryEntry Session(params SessionTask[] items) => new(At("2026-11-12T16:05:00+00:00"), items);
        SessionTask Done = new(Id(1), "Write the report", At("2026-11-12T16:40:00+00:00"), [new SessionSubtask(Id(11), "Outline", At("2026-11-12T16:30:00+00:00"))]);
        SessionTask Open = new(Id(2), "Email Sam", null, [new SessionSubtask(Id(21), "Find the address", null)]);
        NotebookItemViewModel? Row(string text) => notebook.TaskLines().FirstOrDefault(item => item.Text == text);

        // A's session (2 tasks, 1 done) arrives in A's file.
        await received.ReceiveAsync(pcA, "Work PC", [Session(Done, Open)]);
        notebook.Refresh();
        Check("A's session shows on B, with the PC's name", Row("Write the report") is { } d && d.WhenText.Contains("on Work PC") && Row("Email Sam") is { } o && o.WhenText.Contains("on Work PC"),
            string.Join(" | ", notebook.TaskLines().Select(item => item.Text + ": " + item.WhenText)));
        Check("the done one is ticked, the open one is not", Row("Write the report")?.IsTicked == true && Row("Email Sam")?.IsTicked == false);
        Check("a received row offers tick, but no rename or step edits (and says where to edit)",
            Row("Email Sam") is { CanTick: true, CanEdit: false, CanAddStep: false } row && row.EditHint == "Edit it on Work PC");
        Check("its steps show, with no tick of their own and no edits",
            notebook.TaskLines().FirstOrDefault(item => item.Text == "Find the address") is { IsSubtask: true, CanTick: false, CanEdit: false });
        Check("the summary counts them", notebook.TaskCountsText.Contains("1 unfinished") && notebook.TaskCountsText.Contains("1 done"), notebook.TaskCountsText);

        // B ticks A's open task: done on B at once (the settle record), carried to A in B's file.
        Row("Email Sam")!.ToggleCommand!.Execute(null);
        await Task.Delay(300);
        notebook.Refresh();
        Check("B ticks A's open task: shown done at once", Row("Email Sam") is { IsTicked: true }, Row("Email Sam")?.WhenText ?? "gone");
        Check("the tick is a settle record B sends", settled.ForSync().Any(record => record.Id == Id(2) && record.State == SyncPastSettled.Done));
        Row("Write the report")!.ToggleCommand!.Execute(null);
        await Task.Delay(300);
        notebook.Refresh();
        Check("B unticks A's done task: shown open at once", Row("Write the report") is { IsTicked: false } && settled.ForSync().Any(record => record.Id == Id(1) && record.State == SyncPastSettled.Open));

        // Deleted on B: gone, listed in Recently deleted, and still there once A's next file has no such task.
        ((System.Windows.Input.ICommand)Row("Email Sam")!.DeleteCommand).Execute(null);
        await Task.Delay(400);
        notebook.Refresh();
        Check("deleted on B: gone from the Archive", Row("Email Sam") is null && Row("Find the address") is null);
        Check("deleted on B: listed in Recently deleted", notebook.DeletedLines().Count(line => line.Title == "Email Sam") == 1, string.Join(",", notebook.DeletedLines().Select(line => line.Title)));
        Check("deleted on B: a settle record says deleted (A deletes it too)", settled.ForSync().Any(record => record.Id == Id(2) && record.State == SyncPastSettled.Deleted));
        // AR1-fix review B2: restoring another PC's deleted task only settles it again; it never lands in this PC's history or Today.
        DeletedItem? foreignEntry = deleted.Items.FirstOrDefault(item => item.ItemId == Id(2));
        Check("B2: the delete is a foreign entry, not an own-history one", foreignEntry?.Kind == DeletedKind.ForeignPastTask, foreignEntry?.Kind.ToString() ?? "none");
        (bool foreignOk, _) = await tasks.RestoreAsync(foreignEntry!.EntryId);
        notebook.Refresh();
        Check("B2: restored: A's task is back on B (settled again)", foreignOk && Row("Email Sam") is { } back && back.WhenText.Contains("on Work PC") && settled.Of(Id(2))?.State is SyncPastSettled.Open or SyncPastSettled.Done,
            settled.Of(Id(2))?.State ?? "no record");
        Check("B2: ...and A's task is back on A too (the record beats Deleted there)", ArchiveBuilder.Build(new ArchiveInput([], [new ArchiveReceivedDevice(self, "Home PC", [])], [], settled.ForSync(), TaskLists.Empty, clock.GetUtcNow()))
            .Tasks.Count == 0 && settled.Of(Id(2))?.State != SyncPastSettled.Deleted);
        Check("B2: B's own history is unchanged and no Today copy was made", tasks.History.SelectMany(checklist => checklist.Tasks).All(task => task.Id != Id(2))
            && tasks.Current.Tasks.All(task => task.Id != Id(2)) && deleted.Items.All(item => item.ItemId != Id(2)));
        ((System.Windows.Input.ICommand)Row("Email Sam")!.DeleteCommand).Execute(null);
        await Task.Delay(400);
        notebook.Refresh();
        await received.ReceiveAsync(pcA, "Work PC", [Session(Done)]);
        notebook.Refresh();
        Check("deleted on B: still listed once after A's next file no longer has it", notebook.DeletedLines().Count(line => line.Title == "Email Sam") == 1 && Row("Email Sam") is null);

        // A task finished in the one task list (the phone's tick, Queued, Next, To sort) is in Done.
        Guid finishedId = Id(41);
        var finished = new TaskItem(finishedId, "Call the dentist", TaskBin.Done, 1, At("2026-11-01T09:00:00+00:00"), At("2026-11-13T09:00:00+00:00"), At("2026-11-13T09:00:00+00:00")) { DoneAt = At("2026-11-13T09:00:00+00:00") };
        await taskStore.ChangeAsync(null, (lists, _, _) => lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(finished, TaskFieldStamps.None)] });
        await Task.Delay(300);
        notebook.Refresh();
        Check("finished in the task list: in Done, from the task list", Row("Call the dentist") is { Kind: "Done task", IsTicked: true } listed && listed.WhenText.StartsWith("Finished", StringComparison.Ordinal),
            Row("Call the dentist")?.WhenText ?? "gone");
        Check("a task list row offers nothing to change here", Row("Call the dentist") is { CanTick: false, CanEdit: false, HasMenu: false });
        notebook.Search = "dentist";
        Check("search reaches received and list rows", notebook.TaskLines().Count == 1 && notebook.TaskLines()[0].Text == "Call the dentist");
        notebook.Search = "report";
        Check("search reaches another PC's task", notebook.TaskLines().Count(item => !item.IsSubtask) == 1 && notebook.TaskLines().First(item => !item.IsSubtask).Text == "Write the report");
        notebook.Search = string.Empty;

        // Kept past tasks (another PC's, kept here) show too, and drop out when deleted here.
        await kept.KeepAsync(new SyncKeptPast(pcA, "Work PC", At("2026-11-11T09:00:00+00:00"), new SessionTask(Id(61), "Kept from A", null, []), At("2026-11-11T09:00:00+00:00")));
        notebook.Refresh();
        Check("a kept task shows, from the PC", Row("Kept from A") is { CanEdit: false } keptRow && keptRow.WhenText.Contains("kept here from Work PC"), Row("Kept from A")?.WhenText ?? "gone");

        await RestoreOwnAsync(check);

        // The sources have one list: no id twice.
        Check("no id twice", notebook.TaskLines().Count == notebook.TaskLines().Select(item => item.Text + item.Kind).Distinct().Count());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    // AR1-fix review B1: an own past task deleted and restored is back on every device (the restore writes a newer settle record over Deleted).
    private static async Task RestoreOwnAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("ar1fix/pc: B1 " + name, ok, detail);
        string dir = DataDirGuard.NewFolder("ar1fix-b1");
        var clock = new Clock(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        var db = new LocalDatabase(dir);
        var store = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), store, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        Guid self = Guid.Parse("22222222-0000-0000-0000-000000000b00");
        var taskStore = new TaskStore(store, protector, clock) { SelfId = () => self };
        taskStore.ActivateBlocking(
            TaskMigration.Run(new TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var tasks = new SessionTasksService(store, protector, sessions, clock);
        tasks.LoadBlocking();
        var settled = new PastSettledStore(store, clock);
        settled.LoadBlocking();
        var deleted = new RecentlyDeletedStore(store, protector, clock);
        tasks.PastSettled = settled;
        tasks.Deleted = deleted;
        tasks.UseTaskStore(taskStore);
        var actions = new TaskActionsService(taskStore, tasks, clock);
        Guid T(int n) => Guid.Parse($"c1c1c1c1-0000-0000-0000-{n:D12}");
        await actions.AddAsync(T(1), "Own done task", TaskBin.Queued, null, null, null);
        await actions.AddAsync(T(2), "Own open task", TaskBin.Queued, null, null, null);
        await Task.Delay(150);
        await actions.MoveToSessionAsync([T(1), T(2)]);
        await Task.Delay(150);
        Check("setup: a session starts", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Task.Delay(150);
        await tasks.ToggleAsync(T(1));
        sessions.EndSession("ending early on purpose here");
        await Task.Delay(300);
        Check("setup: both tasks are in this PC's history", tasks.History.SelectMany(checklist => checklist.Tasks).Count(task => task.Id == T(1) || task.Id == T(2)) == 2,
            string.Join(",", tasks.History.SelectMany(checklist => checklist.Tasks).Select(task => task.Title)));

        SyncTaskHistoryEntry AsFile() => new(tasks.History.Last().SessionStart, tasks.History.Last().Tasks);
        bool OnOther() => ArchiveBuilder.Build(new ArchiveInput([], [new ArchiveReceivedDevice(Guid.NewGuid(), "Home PC", [AsFile()])], [], settled.ForSync(), TaskLists.Empty, clock.GetUtcNow())).Tasks.Any(row => row.Id == T(1));

        foreach (Guid id in new[] { T(1), T(2) })
        {
            clock.Now += TimeSpan.FromMinutes(1);
            await tasks.EditHistoryAsync(id, null);
            Check($"delete {(id == T(1) ? "done" : "open")}: settled Deleted, kept in Recently deleted", settled.Of(id)?.State == SyncPastSettled.Deleted && deleted.Items.Any(item => item.ItemId == id));
            DeletedItem entry = deleted.Items.First(item => item.ItemId == id);
            clock.Now += TimeSpan.FromMinutes(1);
            (bool ok, _) = await tasks.RestoreAsync(entry.EntryId);
            Check($"restore {(id == T(1) ? "done" : "open")}: back in history, and the settle record beats Deleted (so it is back on every device)",
                ok && tasks.History.SelectMany(checklist => checklist.Tasks).Any(task => task.Id == id)
                && settled.Of(id) is { } record && record.State != SyncPastSettled.Deleted && record.State == (id == T(1) ? SyncPastSettled.Done : SyncPastSettled.Open),
                settled.Of(id)?.State ?? "none");
        }

        Check("restored task shows on another PC's Archive (settle record merged there)", OnOther());

        // Delete on B's line, restore on A's: the newer record wins whichever PC wrote it.
        clock.Now += TimeSpan.FromMinutes(1);
        await tasks.EditHistoryAsync(T(1), null);
        clock.Now += TimeSpan.FromMinutes(1);
        await tasks.RestoreAsync(deleted.Items.First(item => item.ItemId == T(1)).EntryId);
        Check("delete then restore again: still back", settled.Of(T(1))?.State != SyncPastSettled.Deleted && tasks.History.SelectMany(checklist => checklist.Tasks).Any(task => task.Id == T(1)));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
