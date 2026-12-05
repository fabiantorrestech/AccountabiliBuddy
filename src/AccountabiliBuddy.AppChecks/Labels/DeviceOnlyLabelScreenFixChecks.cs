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
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using AccountabiliBuddy.Platform.Windows.Security;

namespace AccountabiliBuddy.AppChecks.Labels;

/// <summary>
/// LB1b review fixes (ADR 89, PC). Session tasks keep the labels and tags other devices keep to themselves (the session record, its copies
/// made by Move to Later, Add to Today and Park, a carried copy, goal counting and the synced history), a typed name never changes the scope
/// of a name that already exists, hidden names stay hidden outside the Tasks page, a view that filters only by hidden labels opens as
/// Default, and a copy never joins what it carries (a typed one does). Names start with "lb1bfix/pc: ". Temp databases only.
/// </summary>
internal static class DeviceOnlyLabelScreenFixChecks
{
    private static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("lb1bfix/pc: " + name, ok, detail);
        var now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock(now);
        string dir = DataDirGuard.NewFolder("lb1bfix");
        var db = new LocalDatabase(dir);
        var docs = new SqliteJsonDocumentStore(db, clock);
        var protector = new DpapiDataProtector();
        var config = new ConfigurationService(new SqliteProfileStore(db, clock), docs, clock);
        var sessions = new SessionController(new SessionEngine(clock), config, clock);
        var settings = new TaskSettingsService(docs, clock, sessions, () => TimeSpan.FromMinutes(10));
        settings.LoadBlocking();
        var store = new TaskStore(docs, protector, clock) { SelfId = () => Pc, DeviceName = id => id == Pc ? "Work PC" : id == Phone ? "Pixel 8" : null };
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
        var views = new TaskViewService(store, settings, account, clock);
        async Task Settle() => await Task.Delay(200);

        TaskLabel Label(string name, double position, IReadOnlyList<Guid>? onlyOn = null) => new(
            TaskLabel.IdFor(name), name, "#2F6BEA", position, now.AddMinutes(-100),
            OnlyOn: onlyOn, OnlyOnStamp: onlyOn is null ? null : new TaskFieldStamp(now.AddMinutes(-100), onlyOn[0]));
        TaskLabel work = Label("Work", 1), secretB = Label("SecretB", 2, [Phone]);
        SyncTagScope clientx = new(TaskScopes.TagIdFor("clientx"), "clientx", [Phone], now.AddMinutes(-100));
        await store.ChangeAsync(null, (lists, self, at) => lists with { Labels = [new SyncTaskLabel(work), new SyncTaskLabel(secretB)], TagScopes = [clientx] });
        Guid T(int n) => Guid.Parse($"b1f1b1f1-0000-0000-0000-{n:D12}");

        // A task as another device made it: its label and tags are the other device's, hidden here (seeded, never typed here).
        async Task Seed(int n, string title, TaskBin bin, Guid? label, params string[] tags) => await store.ChangeAsync(null, (lists, self, at) =>
        {
            var task = new TaskItem(T(n), title, bin, TaskListRules.EndOf(lists, bin), at, at, at, LabelId: label, Tags: tags.Length == 0 ? null : tags);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(task, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Phone)))] };
        });
        TaskItem Live(Guid id) => store.Lists.Tasks.Single(item => item.Id == id && item.Task.IsLive).Task;
        TaskLabel LabelOf(Guid id) => store.Lists.Labels.Single(item => item.Label.Id == id).Label;
        bool StillHidden() => LabelOf(secretB.Id).OnlyOn is [{ } only] && only == Phone && TaskScopes.ScopeOf("clientx", store.Lists.TagScopes) is { OnlyOn: [{ } tagOnly] } && tagOnly == Phone;
        bool OnA(TaskItem task) => TaskScopes.ShownLabel(task.LabelId, store.Lists.Labels.Select(item => item.Label), Phone, null) == secretB.Id
            && TaskScopes.ShownTags(task.Tags, store.Lists.TagScopes, Phone, null) is { } shown && TaskLabels.Has(shown, "clientx");

        string? NameOf(SessionTask? task) => task is null ? null : task.Category ?? tasks.AllCategories.FirstOrDefault(category => category.Id == task.CategoryId)?.Name;

        // ---- the session task keeps the full label and tags (the blocker)
        await Seed(1, "later copy", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await Seed(2, "today copy", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await Seed(3, "parked copy", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await Seed(4, "returned task", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await Settle();
        await actions.MoveToSessionAsync([T(1), T(2), T(3)]);
        await Settle();
        await actions.MoveToSessionAsync([T(4)], "the fourth one is left open on purpose");
        await Settle();
        SessionTask? draftTask = tasks.Current.Tasks.FirstOrDefault(task => task.Id == T(1));
        Check("session: the checklist task keeps the label and the hidden tag (full, filtered only at display)",
            NameOf(draftTask) == "SecretB" && TaskLabels.Has(draftTask!.Labels, "clientx") && TaskLabels.Has(draftTask.Labels, "errands"),
            $"{NameOf(draftTask)} {string.Join(",", draftTask?.Labels ?? [])}");
        Check("session: what a screen shows of it is filtered: no category, no hidden category name",
            draftTask is not null && !tasks.Categories.Any(category => category.Name == "SecretB") && tasks.ShownCategory(draftTask.CategoryId, draftTask.Category, draftTask.CategoryColor) == (null, null)
            && tasks.AllCategories.Any(category => category.Name == "SecretB") && tasks.IsHiddenCategory(draftTask.CategoryId, draftTask.Category));
        Check("session: the category list the service keeps holds the hidden category (so the checklist groups and counts it)", tasks.Current.Tasks.All(task => task.CategoryId is not null));
        Check("session: saving the category list does not join the hidden label", StillHidden() && store.WithoutHidden(tasks.AllCategories).All(category => category.Name != "SecretB"));
        Check("session: adding to Today did not join the hidden label or tag (a copy is not typed here)", StillHidden());
        Check("session: the task in the list still holds them", Live(T(1)).LabelId == secretB.Id || tasks.Current.Tasks.Any(task => task.Id == T(1)));

        Check("session: a session starts", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Settle();
        // #51 (ADR 95): a plain end sends its open tasks back to Next, so the record keeps only the finished ones; T(1) to T(3) are
        // finished here so the past-session copies below still have record tasks to copy, and T(4) is left open to go back.
        foreach (Guid finished in new[] { T(1), T(2), T(3) })
        {
            await tasks.ToggleAsync(finished);
        }

        await Settle();
        sessions.EndSession("ending early on purpose here");
        await Settle();
        SessionChecklist ended = tasks.History.Last();
        IReadOnlyList<SessionTask> record = ended.Tasks;
        Check("record: the ended session's record holds the full label and tags of each task (finished ones; the open one is kept apart for goals)",
            record.Count == 3 && record.All(task => task.IsDone && task.Category == "SecretB" && TaskLabels.Has(task.Labels, "clientx") && TaskLabels.Has(task.Labels, "errands"))
            && ended.ReturnedOpen is [{ } keptOpen] && keptOpen.Id == T(4) && keptOpen.Category == "SecretB" && TaskLabels.Has(keptOpen.Labels, "clientx") && TaskLabels.Has(keptOpen.Labels, "errands"),
            string.Join(" | ", record.Concat(ended.ReturnedOpen ?? []).Select(task => $"{task.Category} {string.Join(",", task.Labels ?? [])}")));
        Check("record: it shows No label here (display filtered)", record.All(task => tasks.ShownCategory(task.CategoryId, task.Category, task.CategoryColor).Name is null));
        TaskItem? returned = store.Lists.Tasks.FirstOrDefault(item => item.Id == T(4) && item.Task.IsLive)?.Task;
        Check("returned (#51): the open task is back in Next as the same task with the hidden label and tags, and it is the same for the owning device",
            returned is { Bin: TaskBin.Next } && returned.LabelId == secretB.Id && TaskLabels.Has(returned.Tags, "clientx") && TaskLabels.Has(returned.Tags, "errands") && OnA(returned),
            $"{returned?.Bin} {returned?.LabelId} {string.Join(",", returned?.Tags ?? [])}");
        Check("returned (#51): going back did not join the hidden label or tag", StillHidden());

        // goal counting: counting is data (label and tag rules), whatever is shown; the open task sent back still counts for the session
        IReadOnlyList<SessionTask> worked = tasks.TasksForGoals(ended.SessionStart!.Value) ?? [];
        var goalSession = new GoalFocusSession([], worked.Where(task => !task.IsDone).ToList(), false);
        Check("goal: focus on a hidden label still counts (the returned task, #51)", worked.Any(task => task.Id == T(4))
            && GoalFocusAttribution.Matches(goalSession, new GoalSourceRule(Guid.NewGuid(), GoalSourceType.FocusLabel, LabelId: secretB.Id), tagsAvailable: true));
        Check("goal: focus on a hidden tag still counts (the returned task, #51)", GoalFocusAttribution.Matches(goalSession, new GoalSourceRule(Guid.NewGuid(), GoalSourceType.FocusTag, Tag: "clientx"), tagsAvailable: true));

        // synced history
        IReadOnlyList<SyncTaskHistoryEntry> forSync = tasks.TaskHistoryForSync();
        List<SessionTask> synced = forSync.SelectMany(entry => entry.Tasks ?? []).ToList();
        Check("history: the synced session history carries the full label and tags", synced.Count >= 3 && synced.All(task => task.Category == "SecretB" && TaskLabels.Has(task.Labels, "clientx")),
            string.Join(" | ", synced.Select(task => $"{task.Category} {string.Join(",", task.Labels ?? [])}")));
        Check("history (#51): the session's checklist in the sync file carries the returned task, open, with the full label and tags",
            worked.Select(task => task.ForSyncFile()).FirstOrDefault(task => task.Id == T(4)) is { IsDone: false } fileTask && fileTask.Category == "SecretB" && TaskLabels.Has(fileTask.Labels, "clientx"));

        // ---- past-session copies keep them (and they reach the device that owns them)
        Guid? laterId = await tasks.MoveHistoryTaskToLaterAsync(T(1));
        await Settle();
        TaskItem? laterTask = laterId is Guid lid ? Live(lid) : null;
        Check("move to Later: the copy keeps the hidden label and tags, and it is the same for the owning device",
            laterTask is not null && laterTask.LabelId == secretB.Id && TaskLabels.Has(laterTask.Tags, "clientx") && TaskLabels.Has(laterTask.Tags, "errands") && OnA(laterTask),
            $"{laterTask?.LabelId} {string.Join(",", laterTask?.Tags ?? [])}");
        Check("move to Later: it did not join the hidden label or tag", StillHidden());

        (AddToTodayResult result, Guid? todayId) = await tasks.AddHistoryTaskToTodayAsync(T(2));
        await Settle();
        SessionTask? todayTask = todayId is Guid tid ? tasks.Current.Tasks.FirstOrDefault(task => task.Id == tid) : null;
        TaskItem? todayStored = todayId is Guid sid && store.Lists.Tasks.Any(item => item.Id == sid && item.Task.IsLive) ? Live(sid) : null;
        Check("add to Today: the copy keeps the hidden label and tags", result == AddToTodayResult.Added && NameOf(todayTask) == "SecretB" && TaskLabels.Has(todayTask!.Labels, "clientx"),
            $"{result} {NameOf(todayTask)} {string.Join(",", todayTask?.Labels ?? [])}");
        Check("add to Today: nor did it join them", StillHidden());
        Check("add to Today: stored in the list it keeps them too (when the list holds it)", todayStored is null || (todayStored.LabelId == secretB.Id && OnA(todayStored)));

        await tasks.ParkHistoryTaskAsync(T(3));
        await Settle();
        TaskItem? parked = store.Lists.Tasks.Where(item => item.Task.IsLive && item.Task.Bin == TaskBin.Sort).Select(item => item.Task).FirstOrDefault(task => task.Title.StartsWith("parked copy", StringComparison.Ordinal));
        Check("park: the come-back keeps the hidden label and tags", parked is not null && parked.LabelId == secretB.Id && OnA(parked), $"{parked?.Title} {parked?.LabelId}");
        Check("park: it did not join them", StillHidden());
        if (parked is not null)
        {
            (AddToTodayResult back, Guid? backId) = await tasks.AddComebackToTodayAsync(parked.Id);
            await Settle();
            TaskItem? backStored = store.Lists.Tasks.Any(item => item.Id == parked.Id && item.Task.IsLive) ? Live(parked.Id) : null;
            SessionTask? backChecklist = tasks.Current.Tasks.FirstOrDefault(task => task.Id == parked.Id);
            Check("come-back to Today: the same task keeps the hidden label and tags", back == AddToTodayResult.Added && ((backStored is not null && backStored.LabelId == secretB.Id && OnA(backStored)) || (NameOf(backChecklist) == "SecretB" && TaskLabels.Has(backChecklist!.Labels, "clientx"))),
                $"{back} {backStored?.LabelId} {NameOf(backChecklist)}");
        }

        // ---- a carried copy keeps them even when the record and the copy don't (belt and braces)
        await Seed(20, "held original", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await store.HoldRunningAsync([T(20)]);
        Guid copyId = T(21);
        await store.ChangeAsync(null, (lists, self, at) =>
        {
            var stripped = new TaskItem(copyId, "stripped copy", TaskBin.Later, TaskListRules.EndOf(lists, TaskBin.Later), at, at, at);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(stripped, TaskFieldStamps.AllAt(new TaskFieldStamp(at, Pc)))] };
        });
        await store.CarryHeldAsync(T(20), copyId);
        await Settle();
        TaskItem carried = Live(copyId);
        Check("carry: a copy that came back without them takes the original's hidden label and tags", carried.LabelId == secretB.Id && TaskLabels.Has(carried.Tags, "clientx") && StillHidden(),
            $"{carried.LabelId} {string.Join(",", carried.Tags ?? [])}");

        // ---- a remote add naming a hidden category resolves to it and joins nothing
        RemoteTaskResult remote = await tasks.AddRemoteAsync(T(40), new SyncTaskRequest(Title: "from the phone", Category: "SecretB"));
        await Settle();
        Check("remote: a phone's add naming a hidden category does not join it", remote is not null && StillHidden() && tasks.AllCategories.Count(category => category.Name == "SecretB") == 1,
            $"{StillHidden()} {tasks.AllCategories.Count(category => category.Name == "SecretB")} {string.Join(",", LabelOf(secretB.Id).OnlyOn ?? [])}");

        // ---- typed names: only a NEW name takes "Only on this device"; a shared one keeps its scope; a hidden one is joined, never replaced
        var self = new object();
        TypedNameScopes.NameState workState = TypedNameScopes.LabelNameState(store, "work");
        string? sharedNote = await TypedNameScopes.ScopeTypedLabelAsync(store, self, work.Id, onlyHere: true, workState);
        Check("name box: only on this device for an existing shared label changes nothing and says where to change it",
            workState == TypedNameScopes.NameState.Shown && LabelOf(work.Id).OnlyOn is null && sharedNote is not null && sharedNote.Contains("Labels screen"), sharedNote ?? "null");
        TypedNameScopes.NameState hiddenState = TypedNameScopes.LabelNameState(store, "secretb");
        string? joinNote = await TypedNameScopes.JoinHiddenLabelAsync(store, self, "secretb");
        await TypedNameScopes.ScopeTypedLabelAsync(store, self, secretB.Id, onlyHere: true, hiddenState);
        Check("name box: a name hidden here is joined and only-on-this-device never overwrites the list with just this PC",
            hiddenState == TypedNameScopes.NameState.Hidden && LabelOf(secretB.Id).OnlyOn is { Count: 2 } both && both.Contains(Phone) && both.Contains(Pc) && joinNote == "“secretb” is also on Pixel 8. This device joined it.",
            $"{hiddenState} {string.Join(",", LabelOf(secretB.Id).OnlyOn ?? [])} {joinNote}");
        TypedNameScopes.NameState freshState = TypedNameScopes.LabelNameState(store, "Fresh");
        await tasks.AdoptCategoryAsync("Fresh", null);
        Guid freshId = TaskLabel.IdFor("Fresh");
        await TypedNameScopes.ScopeTypedLabelAsync(store, self, freshId, onlyHere: true, freshState);
        Check("name box: a new name with only-on-this-device is device-only", freshState == TypedNameScopes.NameState.New && LabelOf(freshId).OnlyOn is [{ } fresh] && fresh == Pc);
        // put the hidden label back as it was for the rest
        await store.ChangeAsync(null, (lists, s, at) => TaskLabelEdits.SetOnlyOn(lists, secretB.Id, [Phone], at, Phone));

        await Seed(50, "uses errands", TaskBin.Later, null, "errands");
        string? tagNoteShared = await TypedNameScopes.ScopeTypedTagAsync(store, self, "errands", onlyHere: true);
        Check("New tag…: an existing shared tag keeps its scope, with a note", store.IsTagShared("errands") && tagNoteShared is not null && tagNoteShared.Contains("shared"), tagNoteShared ?? "null");
        string? tagNoteNew = await TypedNameScopes.ScopeTypedTagAsync(store, self, "brandnew", onlyHere: true);
        Check("New tag…: a tag never used is made device-only", tagNoteNew is null && !store.IsTagShared("brandnew") && TaskScopes.ScopeOf("brandnew", store.Lists.TagScopes) is { OnlyOn: [{ } nt] } && nt == Pc);
        string? tagNoteHidden = await TypedNameScopes.ScopeTypedTagAsync(store, self, "clientx", onlyHere: true);
        Check("New tag…: a hidden tag is joined (both devices stay), never replaced by this PC alone",
            TaskScopes.ScopeOf("clientx", store.Lists.TagScopes) is { OnlyOn: { Count: 2 } tagBoth } && tagBoth.Contains(Phone) && tagBoth.Contains(Pc) && tagNoteHidden == "#clientx is also on Pixel 8. This device joined it.", tagNoteHidden ?? "null");
        await store.ChangeAsync(null, (lists, s, at) => lists with { TagScopes = lists.TagScopes!.Select(scope => scope.Id == clientx.Id ? scope with { OnlyOn = [Phone] } : scope).ToList() });

        // a typed hidden tag in the add box joins it (the add box's path is TaskActions.Add)
        await actions.AddAsync(T(60), "typed hidden tag", TaskBin.Later, null, ["clientx"], null);
        await Settle();
        Check("add box: a hidden tag typed into a new task joins it (this device is added to its list)",
            TaskScopes.ScopeOf("clientx", store.Lists.TagScopes) is { OnlyOn: { Count: 2 } typedBoth } && typedBoth.Contains(Phone) && typedBoth.Contains(Pc) && TaskLabels.Has(Live(T(60)).Tags, "clientx"));
        await store.ChangeAsync(null, (lists, s, at) => lists with { TagScopes = lists.TagScopes!.Select(scope => scope.Id == clientx.Id ? scope with { OnlyOn = [Phone] } : scope).ToList() });
        await actions.AddAsync(T(61), "typed hidden label", TaskBin.Later, secretB.Id, null, null);
        await Settle();
        Check("add box: a hidden label picked for a new task joins it", LabelOf(secretB.Id).OnlyOn is { Count: 2 } lb && lb.Contains(Pc) && lb.Contains(Phone));
        await store.ChangeAsync(null, (lists, s, at) => TaskLabelEdits.SetOnlyOn(lists, secretB.Id, [Phone], at, Phone));

        // ---- a restore of a task with hidden label and tags does not join (a copy)
        TaskLists restoredFrom = new([new SyncTaskItem(new TaskItem(T(70), "restored", TaskBin.Later, 1, now, now, now, LabelId: secretB.Id, Tags: ["clientx"]), TaskFieldStamps.AllAt(new TaskFieldStamp(now, Phone)))], store.Lists.Labels, [], [], null, store.Lists.TagScopes);
        TaskLists placed = TaskListRules.Place(store.Lists, [restoredFrom.Tasks[0].Task], null, Pc, now.AddMinutes(1), null);
        Check("restore: placing a task that carries a hidden label and tag (a copy) keeps both and joins neither",
            placed.Tasks.Single(item => item.Id == T(70)).Task is { } p && p.LabelId == secretB.Id && TaskLabels.Has(p.Tags, "clientx")
            && placed.Labels.Single(item => item.Id == secretB.Id).Label.OnlyOn is [{ } po] && po == Phone && TaskScopes.ScopeOf("clientx", placed.TagScopes) is { OnlyOn: [{ } to] } && to == Phone);

        // ---- the default-view fallback
        TaskView? onlyHidden = await views.CreateAsync("Only B", null, TaskViewConfig.Everything with { Labels = [secretB.Id] });
        views.Select(onlyHidden!.Id);
        TaskViewResult fell = views.Query();
        Check("view: a view filtering only by a hidden label opens as Default, with the note", views.FallbackNote == "Uses a label from Pixel 8. Showing Default." && fell.Groups.SelectMany(group => group.Tasks).Any(),
            $"{views.FallbackNote} {fell.Groups.SelectMany(group => group.Tasks).Count()}");
        Check("view: the saved view is unchanged", views.Active is { } active && active.Config.Labels is [{ } kept] && kept == secretB.Id);
        TaskView? mixed = await views.CreateAsync("Both", null, TaskViewConfig.Everything with { Labels = [secretB.Id, work.Id] });
        views.Select(mixed!.Id);
        views.Query();
        Check("view: a view that also names a shown label keeps its own filter (no fallback)", views.FallbackNote is null);
        views.Select(TaskView.DefaultId);
        views.Query();
        Check("view: the Default view has no note", views.FallbackNote is null);

        // ---- hidden names stay hidden outside the Tasks page
        var reminderSettings = new TaskReminderSettingsService(docs, clock, () => sessions.State.IsActive, () => TimeSpan.FromMinutes(10));
        reminderSettings.LoadBlocking();
        var reminders = new TaskReminderService(store, reminderSettings, docs, clock) { Actions = actions };
        Check("reminders: a reminder card for a task with a hidden label shows no label", reminders.LabelOf(secretB.Id) is null && reminders.LabelOf(work.Id) is { Name: "Work" });
        Check("history rows: the tags of a task are the shown ones (TaskStore.ShownTags)", store.ShownTags(["clientx", "errands"]).SequenceEqual(["errands"]));
        Check("category display: a stored name of a hidden label reads No label, a deleted category keeps its stored name",
            tasks.ShownCategory(null, "SecretB", "#123456") == (null, null) && tasks.ShownCategory(null, "Gone", "#123456") == ("Gone", "#123456") && tasks.ShownCategory(null, "Work", null).Name == "Work");

        // ================= LB1b fix round 2 =================
        // ---- A: the shown category list is one instance until what it is made of changes; a typed category name survives a refresh
        IReadOnlyList<TaskCategory> firstRead = tasks.Categories;
        Check("categories: two reads give the same list instance (no rebuild per read)", ReferenceEquals(firstRead, tasks.Categories) && ReferenceEquals(store.Categories, store.Categories));
        var checklistVm = new AccountabiliBuddy.App.ViewModels.ChecklistViewModel(tasks, AccountabiliBuddy.App.ViewModels.ChecklistMode.Draft, clock);
        AccountabiliBuddy.App.ViewModels.TaskCategoryRowViewModel? typingRow = checklistVm.CategoryRows.FirstOrDefault();
        if (typingRow is not null)
        {
            typingRow.Name = "typing a new name";
        }

        await tasks.AddAsync("makes the checklist refresh", null);
        await Settle();
        Check("categories: a name being typed survives a checklist refresh (same rows, same text)",
            typingRow is not null && checklistVm.CategoryRows.Contains(typingRow) && typingRow.Name == "typing a new name", checklistVm.CategoryRows.Count.ToString());
        // the same categories as a NEW list (what a rebuilt read gives) must not rebuild the rows either: compare by content
        IReadOnlyList<TaskCategory> beforeRemoval = tasks.Categories;
        store.RemovedDevices = () => [Guid.NewGuid()];
        IReadOnlyList<TaskCategory> afterRemoval = tasks.Categories;
        await tasks.AddAsync("refresh again", null);
        await Settle();
        Check("categories: a rebuilt list with the same content leaves the rows and the typed name alone",
            !ReferenceEquals(beforeRemoval, afterRemoval) && beforeRemoval.SequenceEqual(afterRemoval) && typingRow is not null && checklistVm.CategoryRows.Contains(typingRow) && typingRow.Name == "typing a new name");
        // a removed device that was the only other holder of a label makes it shared: the list changes
        store.RemovedDevices = () => [Phone];
        Check("categories: removing the device that kept a label to itself shows it here (the cache follows the removal)",
            tasks.Categories.Any(category => category.Name == "SecretB") && !ReferenceEquals(afterRemoval, tasks.Categories));
        store.RemovedDevices = () => null;
        Check("categories: and it is hidden again when the removal is gone", tasks.Categories.All(category => category.Name != "SecretB"));
        TaskLabel zed = Label("Zed", 3);
        await store.ChangeAsync(null, (lists, s, at) => lists with { Labels = [.. lists.Labels, new SyncTaskLabel(zed)] });
        await Settle();
        Check("categories: a new label gives a new list holding it", !ReferenceEquals(firstRead, tasks.Categories) && tasks.Categories.Any(category => category.Name == "Zed"));
        Guid zedCategory = tasks.Categories.First(category => category.Name == "Zed").Id;
        Guid secretCategory = tasks.AllCategories.First(category => category.Name == "SecretB").Id;

        // ---- B: tomorrow's first task chosen from a list keeps the hidden label and tags (the original is deleted)
        await Seed(80, "first from later", TaskBin.Later, secretB.Id, "clientx", "errands");
        await Settle();
        await tasks.TakeFirstFromListAsync(AccountabiliBuddy.App.ViewModels.PulledListKind.Later, T(80), "first from later");
        await Settle();
        SessionTask? firstLater = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "first from later");
        Check("first task from Later: the checklist task keeps the hidden label and tags", firstLater is not null && NameOf(firstLater) == "SecretB" && TaskLabels.Has(firstLater.Labels, "clientx") && TaskLabels.Has(firstLater.Labels, "errands"),
            $"{NameOf(firstLater)} {string.Join(",", firstLater?.Labels ?? [])}");
        Check("first task from Later: it did not join the hidden label or tag, and a screen shows no label", StillHidden() && firstLater is not null && tasks.ShownCategory(firstLater.CategoryId, firstLater.Category, firstLater.CategoryColor) == (null, null));
        await Seed(81, "first from come-back", TaskBin.Sort, secretB.Id, "clientx", "errands");
        await Settle();
        await tasks.TakeFirstFromListAsync(AccountabiliBuddy.App.ViewModels.PulledListKind.ComeBack, T(81), "first from come-back");
        await Settle();
        SessionTask? firstBack = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "first from come-back");
        Check("first task from Come back to: the checklist task keeps the hidden label and tags", firstBack is not null && NameOf(firstBack) == "SecretB" && TaskLabels.Has(firstBack.Labels, "clientx") && StillHidden(),
            $"{NameOf(firstBack)} {string.Join(",", firstBack?.Labels ?? [])}");

        // ---- carry (shutdown routine): the copy keeps the hidden label and tags
        Check("carry: the hidden tags of a task are told apart from the shown ones", tasks.HiddenTagsOf(["clientx", "errands"]) is ["clientx"] && tasks.HiddenTagsOf(["errands"]) is null && tasks.HiddenTagsOf(null) is null);
        await tasks.AddCarriedAsync("carried copy", secretCategory, tasks.HiddenTagsOf(["clientx", "errands"]));
        await Settle();
        SessionTask? carriedTask = tasks.Current.Tasks.FirstOrDefault(task => task.Title == "carried copy");
        Check("carry: the carried copy keeps the hidden label and tag, joins neither, and shows no label",
            carriedTask is not null && carriedTask.CategoryId == secretCategory && TaskLabels.Has(carriedTask.Labels, "clientx") && StillHidden()
            && tasks.ShownCategory(carriedTask.CategoryId, carriedTask.Category, carriedTask.CategoryColor) == (null, null));
        string shutdownText = File.ReadAllText(Path.Combine(FindApp(), "Services/ShutdownService.cs"));
        Check("carry: the shutdown routine carries an unfinished task through AddCarriedAsync with its hidden category and tags",
            shutdownText.Contains("_tasks.AddCarriedAsync(row.Title, ExistingCategory(row.CategoryId) ?? row.HiddenCategoryId, row.HiddenTags, row.TaskId)", StringComparison.Ordinal)
            && shutdownText.Contains("HiddenCategory(task.CategoryId), _tasks.HiddenTagsOf(task.Labels)", StringComparison.Ordinal));

        // ---- the "done outside a session" record of a ticked Later task keeps them
        await Seed(82, "later ticked", TaskBin.Later, secretB.Id, "clientx", "errands");
        await Settle();
        bool ticked = await tasks.CompleteLaterAsync(T(82));
        await Settle();
        SessionTask? outside = tasks.History.Where(checklist => checklist.OutsideSession).SelectMany(checklist => checklist.Tasks).FirstOrDefault(task => task.Id == T(82));
        Check("done outside a session: the record of a ticked Later task keeps the hidden label and tags",
            ticked && outside is not null && outside.Category == "SecretB" && TaskLabels.Has(outside.Labels, "clientx") && TaskLabels.Has(outside.Labels, "errands") && tasks.ShownCategory(outside.CategoryId, outside.Category, outside.CategoryColor).Name is null,
            $"{ticked} {outside?.Category} {string.Join(",", outside?.Labels ?? [])}");

        // ---- session grouping follows the shown order: a task under a hidden label reads No category and sits with the others of that group (last)
        await tasks.AddAsync("zed task", null, zedCategory);
        await tasks.AddAsync("plain task", null);
        await Settle();
        List<string> order = tasks.Current.Tasks.Select(task => task.Title).ToList();
        Check("grouping: a task under a hidden label comes after the shown categories, with the No category ones",
            order.IndexOf("carried copy") > order.IndexOf("zed task") && order.IndexOf("plain task") > order.IndexOf("zed task"), string.Join(" | ", order));

        // ---- Add to Today during a RUNNING session keeps the hidden label and tags
        Check("running: a session starts", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30)));
        await Settle();
        await Seed(90, "added while running", TaskBin.Queued, secretB.Id, "clientx", "errands");
        await Settle();
        TaskMoveOutcome runningMove = await actions.MoveToSessionAsync([T(90)], "adding one more while the session runs, for the check");
        await Settle();
        SessionTask? runningTask = tasks.Current.Tasks.FirstOrDefault(task => task.Id == T(90));
        Check("running: Add to Today keeps the hidden label and tags in the running checklist",
            tasks.Current.SessionStart is not null && runningTask is not null && NameOf(runningTask) == "SecretB" && TaskLabels.Has(runningTask.Labels, "clientx") && TaskLabels.Has(runningTask.Labels, "errands") && StillHidden(),
            $"{runningMove.Moved} {runningMove.NeedsRoom.Count} {tasks.Current.SessionStart} {NameOf(runningTask)} {string.Join(",", runningTask?.Labels ?? [])}");
        sessions.EndSession("ending the running check early");
        await Settle();

        // ---- Q1101: a view that filters only by tags says "Uses a tag from <device>" (as the phone does); a label says label
        TaskView? tagView = await views.CreateAsync("Only a tag", null, TaskViewConfig.Everything with { Tags = ["clientx"] });
        views.Select(tagView!.Id);
        views.Query();
        Check("view: a view filtering only by a hidden tag opens Default with the tag note", views.FallbackNote == "Uses a tag from Pixel 8. Showing Default.", views.FallbackNote ?? "null");
        Check("view note: a hidden label says label, a hidden tag says tag",
            store.HiddenLabelNote(TaskViewConfig.Everything with { Labels = [secretB.Id] }) == "Uses a label from Pixel 8" && store.HiddenLabelNote(TaskViewConfig.Everything with { Tags = ["clientx"] }) == "Uses a tag from Pixel 8");
        views.Select(TaskView.DefaultId);
        views.Query();
        Check("view note: the Shelf's own note reads the same", File.ReadAllText(Path.Combine(FindApp(), "ViewModels/ShelfViewModel.cs")).Contains("\"Uses a tag from \"", StringComparison.Ordinal));

        // ---- scan: App code reads the raw label and tag lists only through TaskStore's visible API, or from the allow-list below (with reasons)
        ScanApp(Check);
    }

    // Every App source line that reads the task list's raw labels, or builds the old lists' facades, must show only what this device shows
    // (it names LabelShown / ShownTags / TagShown on that line), or sit in an allow-list entry with its reason.
    private static void ScanApp(Action<string, bool, string> report)
    {
        void Check(string name, bool ok, string detail = "") => report(name, ok, detail);
        string app = FindApp();
        var allowed = new (string File, string Reason)[]
        {
            ("Services/Tasks/TaskStore.cs", "the API itself: it owns the raw list and exposes the visible views (Categories, VisibleLabels, ShownTags...)"),
            ("Services/Tasks/TaskLabelService.cs", "the Labels screen's service: shows the visible list; name checks and joins need the full list on purpose (a hidden name is joined, never duplicated)"),
            ("Services/Tasks/TypedNameScopes.cs", "typed names: joining a hidden name needs the full list"),
            ("Services/Backup/BackupAccess.cs", "backups and sync carry every label (ADR 89: hidden ones travel sealed)"),
            ("Services/Tasks/TaskModelMigration.cs", "the one-time migration reads every label"),
            ("Services/Sync/SyncCoordinator.cs", "sync carries every label"),
            ("Services/Sync/TaskConflictSource.cs", "conflicts compare the full records"),
            ("ViewModels/ConflictDialogViewModel.cs", "conflict dialog compares the full records"),
            ("App.axaml.cs", "composition root: sync wiring (every label travels) and the 'Uses a label from' notes, each tests LabelShown"),
        };
        // Line-level entries: one raw read in a file that is otherwise checked. The line must contain the text (so a new raw read next to it is still caught).
        var allowedLines = new (string File, string LineText, string Reason)[]
        {
            ("Services/SessionTasksService.TaskStore.cs", "IReadOnlyList<TaskLabel> labels = store.Lists.Labels", "the picker's list: filtered by LabelShown on the lines below"),
            ("Services/SessionTasksService.TaskStore.cs", "store.Lists.Labels.Select(item => item.Label).FirstOrDefault(item => item.Id == labelId", "an id-to-group lookup in LabelGroupOfCategory (no callers); returns a group icon, never a label name"),
            ("ViewModels/NotebookViewModel.Search.cs", "store.Lists.Labels.Any(item => item.Label.IsLive && item.Label.Id == id)", "only checks that the id exists; TaskSearch.Matcher then hides labels this device does not show"),
            ("Services/Tasks/LabelGroupSetupService.cs", "_store.Lists.Labels.Select(entry => entry.Label).ToList()", "name-clash check before a rename: needs the full list, like TaskLabelService (a hidden name is never duplicated)"),
        };
        var raw = new System.Text.RegularExpressions.Regex(@"Lists\.Labels|_lists\.Labels|TaskFacadeLists\.(Draft|Later|Parked|AutoSaved)\(");
        var leaks = new List<string>();
        foreach (string file in Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(app, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal) || allowed.Any(entry => entry.File == relative))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!raw.IsMatch(lines[i]))
                {
                    continue;
                }

                if (allowedLines.Any(entry => entry.File == relative && lines[i].Contains(entry.LineText, StringComparison.Ordinal)))
                {
                    continue;
                }

                // A statement can span lines: the test may sit in the next two.
                string statement = string.Join(" ", lines.Skip(i).Take(3));
                if (statement.Contains("LabelShown", StringComparison.Ordinal) || statement.Contains("TagShown", StringComparison.Ordinal) || statement.Contains("SameName", StringComparison.Ordinal) && relative.EndsWith("TasksViewModel.Scopes.cs", StringComparison.Ordinal)
                    || relative == "Services/SessionTasksService.TaskStore.cs" && statement.Contains("labelShown: null", StringComparison.Ordinal))
                {
                    continue;
                }

                leaks.Add($"{relative}:{i + 1}");
            }
        }

        Check("scan: App code reads the raw label list only through the visible API or the allow-list", leaks.Count == 0, string.Join(", ", leaks));
        // The row sub-lines and menus filter tags at display.
        string rows = File.ReadAllText(Path.Combine(app, "ViewModels/TasksViewModel.cs"));
        Check("scan: the row's sub-line tags go through ShownTagsOf", rows.Contains("LabelsText(ShownTagsOf(LabelsOf(key)))", StringComparison.Ordinal));
        Check("scan: the tidy-up shows only the shown tags (the History rows' view model is gone since 24d97931: the Archive replaced History)",
            File.ReadAllText(Path.Combine(app, "ViewModels/TidyUpViewModel.cs")).Contains("_store.ShownTags(task.Tags)", StringComparison.Ordinal));
        Check("scan: the Shelf's All labels and chips keep the hidden label ids of the view", File.ReadAllText(Path.Combine(app, "ViewModels/ShelfViewModel.cs")).Contains("Labels = WithHiddenLabelIds(config.Labels, [])", StringComparison.Ordinal));
    }

    private static string FindApp()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "AccountabiliBuddy.App")) && Directory.GetParent(dir) is { } parent)
        {
            dir = parent.FullName;
        }

        string repo = Environment.GetEnvironmentVariable("AB_REPO") ?? RepoPaths.Root + "";
        return Path.Combine(repo, "src", "AccountabiliBuddy.App");
    }
}
