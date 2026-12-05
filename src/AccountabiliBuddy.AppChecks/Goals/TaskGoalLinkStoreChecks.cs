using AccountabiliBuddy.App.Services.Backup;
using AccountabiliBuddy.App.Services.Goals;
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
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.Platform.Windows.Security;
using Material.Icons;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>
/// GS5a (PC): the task goal link on the real stores. The task menu's "Link to goal" and Unlink, the link surviving every path a task takes
/// through the session (move into a session, the session ending, put back, the held copy, the carried copy), the backup round trip through the
/// real export and import, a reopened store, and the goals recounting only when a link, a title or a finish changed. Names start with "gs5a/pc: ".
/// Temp databases only (the guarded data folder).
/// </summary>
internal static class TaskGoalLinkStoreChecks
{
    private static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid GoalA = Guid.Parse("66666666-0000-0000-0000-00000000000a");
    private static readonly Guid GoalB = Guid.Parse("66666666-0000-0000-0000-00000000000b");

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("gs5a/pc: " + name, ok, detail);

        // ---- the menu entry (pure)
        var goals = new List<(Guid Id, string Name, MaterialIconKind Icon)> { (GoalA, "Spanish", MaterialIconKind.School), (GoalB, "Piano", MaterialIconKind.Piano) };
        var calls = new List<string>();
        Task Record(Guid? id, string? name)
        {
            calls.Add(id is null ? "none" : $"{id.Value.ToString("D")[^1]}:{name}");
            return Task.CompletedTask;
        }

        TaskMenuEntry entry = TaskGoalMenu.Entry(goals, GoalB, Record);
        Check("menu: Link to goal lists the goals, ticks the task's own, shows its name at the right and ends with Unlink",
            entry.Header == "Link to goal" && entry.Value == "Piano" && entry.Children![0].Header == "Spanish" && !entry.Children[0].IsChecked && entry.Children[1].IsChecked
            && entry.Children[2].IsSeparator && entry.Children[^1].Header == "Unlink" && entry.Icon == MaterialIconKind.LinkVariant, string.Join("|", entry.Children!.Select(child => child.Header)));
        entry.Children![0].Command!.Execute(null);
        entry.Children[^1].Command!.Execute(null);
        Check("menu: choosing a goal links it (id and name), Unlink clears it", calls.SequenceEqual(["a:Spanish", "none"]), string.Join(",", calls));
        TaskMenuEntry dangling = TaskGoalMenu.Entry(goals, Guid.NewGuid(), Record);
        Check("menu: a link to a goal that no longer exists shows as none (nothing ticked, no value)", dangling.Value is null && dangling.Children!.All(child => !child.IsChecked));
        TaskMenuEntry bulk = TaskGoalMenu.Entry(goals, null, Record);
        Check("menu: for a selection nothing is ticked", bulk.Value is null && bulk.Children!.All(child => !child.IsChecked));
        TaskMenuEntry none = TaskGoalMenu.Entry([], null, Record);
        Check("menu: with no goals the entry is greyed and says so", none.Children is null && none.Command is null && none.Note == "No goals yet");

        // ---- the stores
        var now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock(now);
        string dir = DataDirGuard.NewFolder("gs5a");
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var settings = new TaskSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        settings.LoadBlocking();
        var store = new TaskStore(docs, protector, clock) { SelfId = () => Pc };
        store.ActivateBlocking(
            TaskMigration.Run(new TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var tasks = new SessionTasksService(docs, protector, sessions, clock);
        tasks.LoadBlocking();
        tasks.Settings = settings;
        var settled = new PastSettledStore(docs, clock);
        settled.LoadBlocking();
        tasks.PastSettled = settled;
        var later = new LaterStore(docs, protector, clock);
        later.LoadBlocking();
        tasks.Later = later;
        var comebacks = new ComebackStore(docs, protector, clock);
        comebacks.LoadBlocking();
        tasks.Comebacks = comebacks;
        tasks.UseTaskStore(store);
        later.UseTaskStore(store);
        comebacks.UseTaskStore(store);
        var actions = new TaskActionsService(store, tasks, clock);
        var account = new TaskAccountSettingsService(store);
        async Task Settle() => await Task.Delay(200);
        Guid T(int n) => Guid.Parse($"65f5a5a5-0000-0000-0000-{n:D12}");
        TaskItem Live(Guid id) => store.Lists.Tasks.Single(item => item.Id == id && item.Task.IsLive).Task;
        async Task Seed(int n, string title, TaskBin bin, Guid? goal) => await store.ChangeAsync(null, (lists, self, at) =>
        {
            var task = new TaskItem(T(n), title, bin, TaskListRules.EndOf(lists, bin), at, at, at, GoalId: goal);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(task, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Pc)))] };
        });

        // ---- the action
        await Seed(1, "linked later", TaskBin.Queued, null);
        Check("action: Link to goal on the real store sets the link", await actions.SetGoalAsync([T(1)], GoalA, "Spanish") && Live(T(1)).GoalId == GoalA && store.Lists.Tasks.Single(item => item.Id == T(1)).Stamps.Goal is not null);
        Check("action: relinking to the same goal is a no-op", !await actions.SetGoalAsync([T(1)], GoalA, "Spanish"));
        Check("action: Unlink clears it", await actions.SetGoalAsync([T(1)], null, null) && Live(T(1)).GoalId is null);

        // ---- through a session: moved in, ended early, put back
        await Seed(2, "kept through the session", TaskBin.Queued, GoalA);
        await Seed(3, "also in the session", TaskBin.Queued, GoalB);
        await Settle();
        await actions.MoveToSessionAsync([T(2), T(3)]);
        await Settle();
        bool inSession = tasks.Current.Tasks.Any(task => task.Id == T(2)) && tasks.Current.Tasks.Any(task => task.Id == T(3));
        Check("session: the two linked tasks are on the checklist", inSession);
        Check("session: a session starts", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Settle();
        int toQueued = await tasks.MarkRestUnfinishedAtEndAsync();
        sessions.EndSession("ending early on purpose here");
        await Settle();
        Check("session: End and mark the rest unfinished sends both open tasks back", toQueued == 2, toQueued.ToString());
        TaskItem? back2 = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(2) && item.Task.IsLive)?.Task;
        TaskItem? back3 = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(3) && item.Task.IsLive)?.Task;
        Check("session: after the session ends the unfinished tasks are back in the list with their links (held copy)",
            back2?.GoalId == GoalA && back3?.GoalId == GoalB, $"{back2?.GoalId} {back3?.GoalId} {back2?.Bin} {tasks.Current.Tasks.Count}");

        // ---- a checklist task going back by hand (the pick, a swap): the held copy decides, the checklist never had a goal
        await Seed(4, "put back by hand", TaskBin.Queued, GoalA);
        await store.HoldRunningAsync([T(4)]);
        var onChecklist = TaskSessionMapper.ToSessionTask(Live(T(4)), store.Lists.Labels.Select(item => item.Label).ToList());
        await store.PutBackAsync(null, [onChecklist with { Title = "renamed on the checklist" }], TaskBin.Later);
        await Settle();
        Check("session: PutBackAsync keeps the link and takes the checklist's rename", Live(T(4)).GoalId == GoalA && Live(T(4)).Title == "renamed on the checklist" && Live(T(4)).Bin == TaskBin.Later,
            $"{Live(T(4)).GoalId} {Live(T(4)).Title}");

        // ---- the carried copy: the copy (made from the checklist, no goal) takes the original's link
        await Seed(5, "held original", TaskBin.Queued, GoalB);
        await store.HoldRunningAsync([T(5)]);
        Guid copyId = T(6);
        await store.ChangeAsync(null, (lists, self, at) =>
        {
            var copy = new TaskItem(copyId, "carried copy", TaskBin.Later, TaskListRules.EndOf(lists, TaskBin.Later), at, at, at);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(copy, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Pc)))] };
        });
        await store.CarryHeldAsync(T(5), copyId);
        await Settle();
        Check("carry: the carried copy takes the original's link", Live(copyId).GoalId == GoalB, $"{Live(copyId).GoalId}");
        await Seed(7, "held original without a link", TaskBin.Queued, null);
        await store.HoldRunningAsync([T(7)]);
        Guid linkedCopy = T(8);
        await store.ChangeAsync(null, (lists, self, at) =>
        {
            var copy = new TaskItem(linkedCopy, "copy that has its own link", TaskBin.Later, TaskListRules.EndOf(lists, TaskBin.Later), at, at, at, GoalId: GoalA);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(copy, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Pc)))] };
        });
        await store.CarryHeldAsync(T(7), linkedCopy);
        await Settle();
        Check("carry: an original with no link never clears the copy's own link", Live(linkedCopy).GoalId == GoalA);

        // ---- the backup: the real export, a change, the real restore
        TaskListsAccess access = BackupAccess.Tasks(tasks, comebacks, later, clock, store, account);
        JsonElement exported = access.Export(true);
        string text = exported.GetRawText();
        Check("backup: the export carries the links", text.Contains(GoalA.ToString("D"), StringComparison.Ordinal) && text.Contains(GoalB.ToString("D"), StringComparison.Ordinal));
        await actions.SetGoalAsync([T(2), T(3), T(4)], null, null);
        Check("backup: (links cleared on three tasks)", Live(T(2)).GoalId is null && Live(T(3)).GoalId is null && Live(T(4)).GoalId is null);
        clock.Now = now.AddMinutes(5);
        string result = await access.Import(exported, true);
        await Settle();
        Check("backup: restoring brings the links back over the later clear (a restore is stamped now)",
            Live(T(2)).GoalId == GoalA && Live(T(3)).GoalId == GoalB && Live(T(4)).GoalId == GoalA, result + " " + $"{Live(T(2)).GoalId} {Live(T(3)).GoalId} {Live(T(4)).GoalId}");

        // ---- a reopened store reads what was saved
        await Task.Delay(300);
        var reopened = new TaskStore(docs, protector, clock) { SelfId = () => Pc };
        bool opened = reopened.LoadBlocking();
        Check("reopen: the saved lists hold the links (the document keeps goalId sealed with the rest)",
            opened && reopened.Lists.Tasks.Where(item => item.Task.IsLive && item.Task.GoalId is not null).Select(item => item.Id).ToHashSet().SetEquals([T(2), T(3), T(4), T(5), copyId, linkedCopy]),
            string.Join(",", reopened.Lists.Tasks.Where(item => item.Task.IsLive && item.Task.GoalId is not null).Select(item => item.Task.Title)));

        // ---- S4 / Q1121: tomorrow's first task picked in the shutdown routine keeps its id, so the link, the due date and the number come along
        var due = new DateOnly(2026, 12, 1);
        await store.ChangeAsync(null, (lists, self, at) =>
        {
            var task = new TaskItem(T(30), "first for tomorrow", TaskBin.Later, TaskListRules.EndOf(lists, TaskBin.Later), at, at, at, DueOn: due, GoalId: GoalA);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(task, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Pc)) with { Goal = new TaskFieldStamp(at, Pc) })] };
        });
        await Settle();
        clock.Now = clock.Now.AddSeconds(1); // the pick must be strictly newer than the task's own stamps (a move is a newer bin stamp)
        DateTimeOffset reminderAt = clock.Now.AddMinutes(1);
        await actions.AddReminderAsync(T(30), TaskReminder.Absolute, reminderAt, TaskCalendarDestination.Nowhere);
        await Settle();
        clock.Now = clock.Now.AddSeconds(1);
        await tasks.TakeFirstFromListAsync(AccountabiliBuddy.App.ViewModels.PulledListKind.Later, T(30), "first for tomorrow");
        await Settle();
        Check("take first: the checklist task has the list task's own id (not a new one)", tasks.Current.Tasks.Any(task => task.Id == T(30)),
            string.Join(",", tasks.Current.Tasks.Select(task => task.Id.ToString("D")[^2..])));
        TaskItem? planned = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(30) && item.Task.IsLive)?.Task;
        Check("take first: with no session running it is live in the Session bin, not held, and kept its goal link, due date and reminder",
            planned is { Bin: TaskBin.Session, GoalId: var plannedGoal, DueOn: var plannedDue } && plannedGoal == GoalA && plannedDue == due && planned.Reminders is { Count: 1 } && !store.IsHeld(T(30)),
            $"{planned?.Bin} {planned?.GoalId} {planned?.DueOn} {planned?.Reminders?.Count} held={store.IsHeld(T(30))}");
        Check("take first (second session): a session starts", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Settle();
        int sentBack = await tasks.MarkRestUnfinishedAtEndAsync();
        sessions.EndSession("ending early on purpose here");
        await Settle();
        TaskItem? firstBack = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(30) && item.Task.IsLive)?.Task;
        Check("take first: after the session it is back in the list as the same task with its goal link, due date and reminder (the held copy puts it back whole)",
            firstBack is { GoalId: var goal, DueOn: var dueOn } && goal == GoalA && dueOn == due && firstBack.Reminders is { Count: 1 },
            $"{sentBack} {firstBack?.GoalId} {firstBack?.DueOn} {firstBack?.Reminders?.Count}");

        // ---- SH1: tomorrow's first task picked from a past session is a new task that takes the held original's goal link.
        // #51 (ADR 95): a plain end sends an open task back to Next as the same task (its link with it), so a past session's record
        // holds only finished tasks; the pick is made from one of those (Done today), whose copy is still held.
        await Seed(40, "finished in the session", TaskBin.Queued, GoalB);
        await Seed(42, "left open in the session", TaskBin.Queued, GoalA);
        await Settle();
        // A minute on: a record whose start is within 5 s of the last one's is taken as that session's end replayed, and not written again.
        clock.Now = clock.Now.AddMinutes(1);
        await actions.MoveToSessionAsync([T(40), T(42)]);
        await Settle();
        Check("take first (SH1 setup): a session starts with it", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)) && store.IsHeld(T(40)));
        await Settle();
        await tasks.ToggleAsync(T(40));
        await Settle();
        sessions.EndSession("ending early on purpose here");
        await Settle();
        TaskItem? returnedOpen = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(42) && item.Task.IsLive)?.Task;
        Check("plain end (#51): the open task is back in Next as the same task with its goal link", returnedOpen is { Bin: TaskBin.Next } && returnedOpen.GoalId == GoalA,
            $"{returnedOpen?.Bin} {returnedOpen?.GoalId}");
        clock.Now = clock.Now.AddSeconds(1);
        await tasks.TakeFirstFromListAsync(AccountabiliBuddy.App.ViewModels.PulledListKind.DoneToday, T(40), "unfinished again");
        await Settle();
        Guid? pickedId = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "unfinished again")?.Id;
        TaskItem? picked = pickedId is Guid pid ? store.Lists.Tasks.FirstOrDefault(item => item.Id == pid && item.Task.IsLive)?.Task : null;
        Check("take first: a pick from a past session is a new task that carries the held original's goal link (SH1)", pickedId is not null && pickedId != T(40) && picked?.GoalId == GoalB, $"picked={pickedId} {picked?.GoalId}");

        // ---- GS5b review S2: the shutdown's Unfinished step (AddCarriedAsync with the row's checklist task id) keeps the goal link
        await Seed(41, "carried at shutdown", TaskBin.Queued, GoalB);
        await Settle();
        clock.Now = clock.Now.AddMinutes(1);
        await actions.MoveToSessionAsync([T(41)]);
        await Settle();
        Check("shutdown carry (setup): a session starts with the linked task", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)) && store.IsHeld(T(41)));
        await Settle();
        // #51: left open it would go back to Next itself; finished, its record row and held copy stay (as a pre-#51 record's open row does).
        await tasks.ToggleAsync(T(41));
        await Settle();
        sessions.EndSession("ending early on purpose here");
        await Settle();
        clock.Now = clock.Now.AddSeconds(1);
        await tasks.AddCarriedAsync("carried at shutdown (tomorrow)", null, null, T(41));
        await Settle();
        Guid? carriedId = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "carried at shutdown (tomorrow)")?.Id;
        TaskItem? carried = carriedId is Guid cid ? store.Lists.Tasks.FirstOrDefault(item => item.Id == cid && item.Task.IsLive)?.Task : null;
        Check("shutdown carry: the Unfinished step's carried task is a new task that keeps the original's goal link", carriedId is not null && carriedId != T(41) && carried?.GoalId == GoalB, $"carried={carriedId} {carried?.GoalId}");
        await tasks.AddCarriedAsync("carried by hand", null, null);
        await Settle();
        Guid? byHandId = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "carried by hand")?.Id;
        Check("shutdown carry: a row with no checklist task id (made by hand) is carried with no link, as before",
            byHandId is Guid bid && store.Lists.Tasks.First(item => item.Id == bid).Task.GoalId is null);

        // ---- the goals recount only when a link, a title or a finish changed
        var goalStore = new GoalStore(docs, protector, clock);
        var data = new GoalSourceDataService((from, to) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, goalStore, clock);
        IReadOnlyList<GoalTaskLink> links = [new GoalTaskLink(T(1), GoalA, "one", null)];
        data.TaskLinks = () => links;
        int changed = 0;
        data.Changed += (_, _) => changed++;
        data.TaskLinksMaybeChanged();
        Check("recount: the first links recount once", changed == 1 && data.Current.TaskLinks!.Count == 1, changed.ToString());
        data.TaskLinksMaybeChanged();
        data.TaskLinksMaybeChanged();
        Check("recount: the same links again (a task moved, a note typed) recount nothing", changed == 1, changed.ToString());
        links = [new GoalTaskLink(T(1), GoalA, "one", now)];
        data.TaskLinksMaybeChanged();
        Check("recount: a finished task recounts", changed == 2 && data.Current.TaskLinks![0].IsDone);
        links = [new GoalTaskLink(T(1), GoalA, "renamed", now)];
        data.TaskLinksMaybeChanged();
        Check("recount: a rename (the goal page lists titles) recounts", changed == 3);
        links = [];
        data.TaskLinksMaybeChanged();
        Check("recount: the last link gone recounts", changed == 4 && data.Current.TaskLinks!.Count == 0);
        data.TaskLinks = null;
        data.TaskLinksMaybeChanged();
        Check("recount: no source of links and none held recounts nothing", changed == 4);
    }
}
