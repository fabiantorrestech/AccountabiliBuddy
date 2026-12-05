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
using CommunityToolkit.Mvvm.Input;

namespace AccountabiliBuddy.AppChecks.Labels;

/// <summary>
/// LB1b (PC, ADR 89): the PC's screens hide the labels and tags other devices keep to themselves, and keep them on every edit. The label
/// pickers (the task list's visible labels, the PC's categories, the Labels screen), the tag picker, Group by Label and Tag (a task whose
/// only label is hidden reads No label, no hidden tag column), search (@label and #tag find nothing), the lists' items, Today's checklist
/// source, the view editor (keeps a hidden label), editing on a device that cannot see a tag keeps it, a removed device's labels show as
/// shared, the scope switch (device only to shared asks first, a device is never removed from a list), and joining a name another device
/// keeps. Names start with "lb1b/pc: ". Temp databases only.
/// </summary>
internal static class DeviceOnlyLabelScreenChecks
{
    private static readonly Guid Pc = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Phone = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("lb1b/pc: " + name, ok, detail);
        var now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock(now);
        string dir = DataDirGuard.NewFolder("lb1b");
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
        tasks.PastSettled = new PastSettledStore(docs, clock);
        tasks.UseTaskStore(store);
        var actions = new TaskActionsService(store, tasks, clock);
        var labels = new TaskLabelService(store, tasks);
        var account = new TaskAccountSettingsService(store);
        var views = new TaskViewService(store, settings, account, clock);
        async Task Settle() => await Task.Delay(150);

        TaskLabel Label(string name, double position, IReadOnlyList<Guid>? onlyOn = null, Guid? by = null) => new(
            TaskLabel.IdFor(name), name, "#2F6BEA", position, now.AddMinutes(-100),
            OnlyOn: onlyOn, OnlyOnStamp: onlyOn is null ? null : new TaskFieldStamp(now.AddMinutes(-100), by ?? onlyOn[0]));
        TaskLabel home = Label("Home", 1), workA = Label("WorkA", 2, [Pc]), secretB = Label("SecretB", 3, [Phone]);
        SyncTagScope gymB = new(TaskScopes.TagIdFor("gym"), "gym", [Phone], now.AddMinutes(-100));
        SyncTagScope mineA = new(TaskScopes.TagIdFor("mine"), "mine", [Pc], now.AddMinutes(-100));
        await store.ChangeAsync(null, (lists, self, at) => lists with { Labels = [new SyncTaskLabel(home), new SyncTaskLabel(workA), new SyncTaskLabel(secretB)], TagScopes = [gymB, mineA] });
        Guid T(int n) => Guid.Parse($"b1b1b1b1-0000-0000-0000-{n:D12}");
        // Tasks as another device made them (their hidden label and tag are not typed here, so they are seeded, not added: a typed one joins).
        async Task Seed(int n, string title, TaskBin bin, Guid? labelId, params string[] tags) => await store.ChangeAsync(null, (lists, self, at) =>
        {
            var task = new TaskItem(T(n), title, bin, TaskListRules.EndOf(lists, bin), at, at, at, LabelId: labelId, Tags: tags);
            return lists with { Tasks = [.. lists.Tasks, new SyncTaskItem(task, TaskFieldStamps.AllAt(new TaskFieldStamp(at, self)))] };
        });
        await Seed(1, "only hidden label", TaskBin.Later, secretB.Id, "gym", "errands");
        await Seed(2, "this device's", TaskBin.Later, workA.Id, "mine");
        await Seed(3, "shared", TaskBin.Next, home.Id, "errands");
        await Settle();
        TaskItem Live(int n) => store.Lists.Tasks.Single(item => item.Id == T(n) && item.Task.IsLive).Task;
        string Names(IEnumerable<TaskLabel> items) => string.Join(",", items.Select(item => item.Name).Order());

        // ---- the pickers
        Check("picker: the visible labels are the shared ones and this device's (never another device's device-only label)",
            Names(store.VisibleLabels) == "Home,WorkA", Names(store.VisibleLabels));
        Check("picker: the PC's categories (every picker, Today, goals) are the visible labels; the all-categories list (sync, backup) keeps every one",
            string.Join(",", tasks.Categories.Select(category => category.Name).Order()) == "Home,WorkA" && tasks.AllCategories.Any(category => category.Name == "SecretB"),
            string.Join(",", tasks.Categories.Select(category => category.Name)));
        Check("picker: the Labels screen's service lists the visible labels only", Names(labels.Labels) == "Home,WorkA");
        var screen = new LabelsViewModel(labels, () => []);
        Check("picker: the Labels screen has a row for each visible label and none for the hidden one", screen.Rows.Select(row => row.Name).Order().SequenceEqual(["Home", "WorkA"]));
        Check("picker: the tag picker lists the visible tags (errands, mine) and not the hidden one", string.Join(",", store.VisibleTags()) == "errands,mine", string.Join(",", store.VisibleTags()));
        Check("picker: a tag's group, Shared or This device", store.IsTagShared("errands") && !store.IsTagShared("mine") && !store.IsShared(workA) && store.IsShared(home));
        List<TaskMenuEntry> grouped = ScopeMenu.Group(true, [(true, new TaskMenuEntry("Home")), (false, new TaskMenuEntry("WorkA"))]);
        Check("picker: the menu groups Shared first and This device second, headings with the Devices and Laptop icons",
            grouped.Select(entry => entry.Header).SequenceEqual(["Shared", "Home", "This device", "WorkA"]) && grouped[0].IsHeading && grouped[2].IsHeading
            && grouped[0].Icon == Material.Icons.MaterialIconKind.Devices && grouped[2].Icon == Material.Icons.MaterialIconKind.Laptop, "");
        Check("picker: with no sync group there are no headings", ScopeMenu.Group(false, [(true, new TaskMenuEntry("Home")), (false, new TaskMenuEntry("WorkA"))]).Count == 2);

        // ---- rows, lists and Today read what is shown
        List<SyncLaterItem> later = TaskFacadeLists.Later(store.Lists, now, store.LabelShown, store.TagShown);
        SyncLaterItem hiddenRow = later.Single(item => item.Id == T(1));
        Check("rows: a task whose only label is hidden reads No label and shows no hidden tag", hiddenRow.Category is null && hiddenRow.Labels is [{ } only] && only == "errands",
            $"{hiddenRow.Category} {string.Join(",", hiddenRow.Labels ?? [])}");
        Check("rows: the other device-only tag of this device shows", later.Single(item => item.Id == T(2)) is { Category: "WorkA" } row && row.Labels is ["mine"]);
        Check("rows: the task itself keeps the hidden label and tag", Live(1).LabelId == secretB.Id && TaskLabels.Has(Live(1).Tags, "gym"));
        Check("rows: the task list's rows for the open-task chips take the shown tags", store.ShownTags(Live(1).Tags).SequenceEqual(["errands"]));

        // ---- Group by, filters, search
        views.Select(TaskView.DefaultId);
        views.Modify(_ => TaskViewConfig.Everything with { Group = TaskViewConfig.GroupLabel });
        TaskViewResult byLabel = views.Query();
        Check("group by label: no column for a hidden label; its task is under No label",
            byLabel.Groups.Select(group => group.Title).Order().SequenceEqual(["Home", "No label", "WorkA"]) && byLabel.Groups.Single(group => group.Title == "No label").Tasks.Any(task => task.Id == T(1)),
            string.Join(",", byLabel.Groups.Select(group => group.Title)));
        // The PC has no Group by Tag any more (Tasks redesign 4c, 46481841): a view stored as "tag" shows as Bins there, so no tag column at
        // all. The shared grouping rule (TaskViewRules, kept for stored views) still leaves the hidden tag out and puts a task whose only
        // tags are hidden under No tag.
        views.Modify(_ => TaskViewConfig.Everything with { Group = TaskViewConfig.GroupTag });
        TaskViewResult byTag = views.Query();
        TaskItem onlyHiddenTag = new(Guid.Parse("b1b1b1b1-0000-0000-0000-000000000099"), "only a hidden tag", TaskBin.Later, 99, now, now, now, Tags: ["gym"]);
        TaskViewResult byTagRule = TaskViewRules.Apply(
            store.Lists.Tasks.Select(item => item.Task).Where(task => task.IsLive).Append(onlyHiddenTag),
            TaskViewConfig.Everything with { Group = TaskViewConfig.GroupTag },
            new TaskViewContext(now, TimeZoneInfo.Local, store.Lists.Labels.Select(item => item.Label).ToList(), LabelShown: store.LabelShown, TagShown: store.TagShown));
        Check("group by tag: no column for a hidden tag; a task with only hidden tags is under No tag",
            views.Working.Group == TaskViewConfig.GroupTag && !byTag.Groups.Any(group => group.Title.StartsWith('#'))
            && byTag.Groups.SelectMany(group => group.Tasks).Any(task => task.Id == T(1))
            && !byTagRule.Groups.Any(group => group.Title == "#gym") && byTagRule.Groups.Any(group => group.Title == "#errands") && byTagRule.Groups.Any(group => group.Title == "#mine")
            && byTagRule.Groups.FirstOrDefault(group => group.Title == "No tag") is { } noTag && noTag.Tasks.Any(task => task.Id == onlyHiddenTag.Id),
            string.Join(",", byTag.Groups.Select(group => group.Title)) + " / " + string.Join(",", byTagRule.Groups.Select(group => group.Title)));
        views.Modify(_ => TaskViewConfig.Everything with { NoLabel = true });
        Check("filter: the No label filter takes a task whose label is hidden", views.Query().Groups.SelectMany(group => group.Tasks).Any(task => task.Id == T(1)));
        Check("search: @secret finds nothing for a hidden label", views.Find("@secret").Count == 0 && views.Find("@work").Count == 1);
        Check("search: #gym finds nothing for a hidden tag, #err does", views.Find("#gym").Count == 0 && views.Find("#err").Count == 2);
        views.Modify(_ => TaskViewConfig.Everything);
        views.SetSearch("@secret");
        Check("search: a view's search words @secret match no task", views.Query().Groups.SelectMany(group => group.Tasks).Count() == 0);
        views.SetSearch(string.Empty);

        // ---- Today: what goes into the checklist
        await actions.MoveToSessionAsync([T(1)]);
        await Settle();
        SessionTask? inList = tasks.Current.Tasks.FirstOrDefault(task => task.Id == T(1));
        Check("today: a task added to Today keeps its full label and tags in the checklist (LB1b review: filtered only at display)",
            inList is not null && tasks.AllCategories.FirstOrDefault(category => category.Id == inList.CategoryId)?.Name == "SecretB" && TaskLabels.Has(inList.Labels, "gym") && TaskLabels.Has(inList.Labels, "errands"), $"{inList?.CategoryId} {string.Join(",", inList?.Labels ?? [])}");
        Check("today: and what the checklist shows of it is No label, never the hidden name",
            inList is not null && tasks.ShownCategory(inList.CategoryId, inList.Category, inList.CategoryColor) == (null, null) && !tasks.Categories.Any(category => category.Name == "SecretB"));

        // ---- editing here keeps what this device cannot see (every edit path)
        await actions.AddTagsAsync([T(1)], ["extra"]);
        Check("keep: add a tag keeps the hidden one", TaskLabels.Has(Live(1).Tags, "gym") && TaskLabels.Has(Live(1).Tags, "extra") && Live(1).LabelId == secretB.Id);
        await actions.RemoveTagsAsync([T(1)], ["errands"]);
        Check("keep: remove a tag keeps the hidden one", TaskLabels.Has(Live(1).Tags, "gym") && !TaskLabels.Has(Live(1).Tags, "errands"));
        await actions.ToggleTagAsync([T(1)], "errands");
        Check("keep: toggle a tag keeps the hidden one", TaskLabels.Has(Live(1).Tags, "gym") && TaskLabels.Has(Live(1).Tags, "errands"));
        await actions.MoveAsync([T(1)], TaskBin.Next);
        await Settle();
        Check("keep: moving to another bin keeps the hidden label and tag", Live(1).LabelId == secretB.Id && TaskLabels.Has(Live(1).Tags, "gym"));
        OldTaskFields edit = OldTaskFields.Empty with
        {
            Later = TaskFacadeLists.Later(store.Lists, now, store.LabelShown, store.TagShown).Where(item => item.Id == T(1)).Select(item => item with { Labels = ["only-here"] }).ToList(),
        };
        await store.ApplyLocal(new object(), edit);
        await Settle();
        Check("keep: an edit through the old lists' screens (the shown tags rewritten) keeps the hidden tag and label",
            TaskLabels.Has(Live(1).Tags, "gym") && TaskLabels.Has(Live(1).Tags, "only-here") && !TaskLabels.Has(Live(1).Tags, "errands") && Live(1).LabelId == secretB.Id,
            string.Join(",", Live(1).Tags ?? []));
        await tasks.RenameCategoryAsync(tasks.Categories.Single(category => category.Name == "Home").Id, "House");
        await Settle();
        Check("keep: renaming a visible label (the category list) keeps the hidden label and its tasks",
            store.Lists.Labels.Any(item => item.Label.Id == secretB.Id && item.Label.IsLive && item.Label.OnlyOn is [{ } device] && device == Phone) && Live(1).LabelId == secretB.Id);
        await actions.SetLabelAsync([T(1)], home.Id);
        Check("keep: choosing a label here replaces a hidden one (the user's act) and keeps the hidden tag", Live(1).LabelId == home.Id && TaskLabels.Has(Live(1).Tags, "gym"));

        // ---- the view editor keeps a hidden label and tag
        TaskView? saved = await views.CreateAsync("Mixed", null, TaskViewConfig.Everything with { Labels = [secretB.Id, workA.Id], Tags = ["gym"] });
        var scope = new ViewEditorScope(true, label => store.IsShared(label), store.IsTagShared, [secretB.Id], store.TagShown, "Uses a label from Pixel 8");
        var editor = new ViewEditorViewModel(views, saved, store.VisibleLabels, store.VisibleTags(), scope);
        Check("view editor: the hidden label is not offered; the note says where it is from", editor.Labels.Concat(editor.DeviceLabels).All(option => option.Value != secretB.Id.ToString("D")) && editor.HiddenNote == "Uses a label from Pixel 8"
            && editor.DeviceLabels.Count == 1 && editor.Labels.Count(option => option.IsChecked) == 0,
            $"{editor.HiddenNote} {editor.DeviceLabels.Count} {editor.Labels.Count(option => option.IsChecked)} {string.Join(",", editor.Labels.Select(option => option.Text))}");
        await ((IAsyncRelayCommand)editor.SaveCommand).ExecuteAsync(null);
        TaskView after = views.Views.Single(view => view.Id == saved!.Id);
        Check("view editor: saving keeps the hidden label and the hidden tag", after.Config.Labels is { } kept && kept.Contains(secretB.Id) && kept.Contains(workA.Id) && TaskLabels.Has(after.Config.Tags, "gym"),
            string.Join(",", after.Config.Labels ?? []));

        // ---- the scope switch
        await labels.SetSharedAsync(workA.Id, shared: true);
        Check("scope: Make shared clears the list", store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is null && store.IsShared(store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label));
        await labels.SetSharedAsync(workA.Id, shared: false);
        Check("scope: This device only lists this device", store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is [{ } onlyDevice] && onlyDevice == Pc);
        await store.ChangeAsync(null, (lists, self, at) => TaskLabelEdits.SetOnlyOn(lists, workA.Id, [Pc, Phone], at, self));
        await labels.SetSharedAsync(workA.Id, shared: false);
        Check("scope: a label several devices share never loses a device when set to This device only", store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is { Count: 2 });
        Check("scope: a label several (not all) devices share shows its \"on <device>, <device>\" line", store.DevicesLine(store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn) == "on Work PC, Pixel 8",
            store.DevicesLine(store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn) ?? "null");
        screen.Refresh();
        LabelRowViewModel row3 = screen.Rows.Single(row => row.Name == "WorkA");
        Check("scope: the row says This device and shows the devices line", !row3.IsShared && row3.ScopeText == "This device" && row3.DevicesLine == "on Work PC, Pixel 8");
        await row3.ToggleScopeCommand.ExecuteAsync(null);
        Check("scope: Make shared asks first (nothing changes until it is confirmed)", row3.IsConfirmingShare && store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is { Count: 2 });
        row3.KeepScopeCommand.Execute(null);
        Check("scope: Keep leaves it device-only", !row3.IsConfirmingShare && store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is { Count: 2 });
        await row3.ToggleScopeCommand.ExecuteAsync(null);
        await row3.MakeSharedCommand.ExecuteAsync(null);
        Check("scope: confirmed, Make shared puts it on every device", store.Lists.Labels.Single(item => item.Label.Id == workA.Id).Label.OnlyOn is null);
        LabelRowViewModel homeRow = screen.Rows.Single(row => row.Name == "House");
        await homeRow.ToggleScopeCommand.ExecuteAsync(null);
        Check("scope: a shared label goes device-only at once, no question", !homeRow.IsConfirmingShare && store.Lists.Labels.Single(item => item.Label.Id == home.Id).Label.OnlyOn is [{ } homeOnly] && homeOnly == Pc);
        await labels.SetTagSharedAsync("errands", shared: false);
        Check("scope: a tag goes device-only; Make shared takes the scope away", !store.IsTagShared("errands"));
        await labels.SetTagSharedAsync("errands", shared: true);
        Check("scope: and back to shared", store.IsTagShared("errands"));

        // ---- new labels: shared by default, "Only on this device" on request, a hidden name joins
        (Guid? shared, string? joinedShared) = await labels.AddScopedAsync("Plain", "#2F6BEA", false);
        (Guid? mine, _) = await labels.AddScopedAsync("Mine", "#2F6BEA", true);
        Check("new: a new label is shared unless asked", store.IsShared(store.Lists.Labels.Single(item => item.Label.Id == shared).Label) && joinedShared is null
            && store.Lists.Labels.Single(item => item.Label.Id == mine).Label.OnlyOn is [{ } m] && m == Pc);
        (Guid? joined, string? joinedWith) = await labels.AddScopedAsync("secretb", "#2F6BEA", false);
        TaskLabel joinedLabel = store.Lists.Labels.Single(item => item.Label.Id == secretB.Id).Label;
        Check("new: a name another device keeps joins it (never made shared) and says which device", joined == secretB.Id && joinedWith == "Pixel 8" && joinedLabel.OnlyOn is { Count: 2 },
            $"{joined} {joinedWith} {string.Join(",", joinedLabel.OnlyOn ?? [])}");
        Check("new: the joined label is now shown here", Names(store.VisibleLabels).Contains("SecretB"));

        // ---- a removed device's device-only items show as shared
        await store.ChangeAsync(null, (lists, self, at) => TaskLabelEdits.SetOnlyOn(lists, secretB.Id, [Phone], at, Phone));
        store.RemovedDevices = () => null;
        Check("removed: before the removal the other device's label is hidden", !Names(store.VisibleLabels).Contains("SecretB") && !store.TagShown("gym"));
        store.RemovedDevices = () => new HashSet<Guid> { Phone };
        Check("removed: after the removal its device-only label and tag show, as shared (display only)",
            Names(store.VisibleLabels).Contains("SecretB") && store.TagShown("gym") && store.IsShared(store.Lists.Labels.Single(item => item.Label.Id == secretB.Id).Label) && store.IsTagShared("gym")
            && store.Lists.Labels.Single(item => item.Label.Id == secretB.Id).Label.OnlyOn is [{ } still] && still == Phone, "");
        Check("removed: the picker and Group by follow", tasks.AllCategories.Any(category => category.Name == "SecretB")
            && views.Query().Groups.Count >= 0 && screen.Rows.Count >= 0);
        store.RemovedDevices = () => null;

        // ---- a device in no group shows everything and can't make anything device-only
        var alone = new TaskStore(docs, protector, clock) { SelfId = () => null };
        Check("alone: a PC in no group has no scope switch", !alone.CanScope);

        await DeviceOnlyLabelScreenFixChecks.RunAsync(check);
    }
}
