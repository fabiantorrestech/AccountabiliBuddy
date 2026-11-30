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

namespace AccountabiliBuddy.AppChecks.Tasks;

/// <summary>Round 2 R3: Tasks PC Today strip, bin columns (device-local order), Options, the hidden Shelf in a session.</summary>
internal static class TasksTodayStripAndColumnsChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var store = w.Store;
        var config = w.Config;
        var wait = w.Wait;
        var noopR3 = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
        string r3Dir = DataDirGuard.NewFolder("r3");
        var r3Db = new LocalDatabase(r3Dir);
        var r3Store = new SqliteJsonDocumentStore(r3Db, clock);
        var r3Config = new ConfigurationService(new SqliteProfileStore(r3Db, clock), r3Store, clock);
        var r3Sessions = new SessionController(new SessionEngine(clock), r3Config, clock);
        var r3Settings = new TaskSettingsService(r3Store, clock, r3Sessions, () => wait);
        r3Settings.LoadBlocking();
        Guid R(int n) => Guid.Parse($"cccccccc-0000-0000-0000-{n:D12}");
        async Task Settle3() => await Task.Delay(150);
        var r3Tasks = new TaskStore(r3Store, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => R(1) };
        r3Tasks.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var r3Session = new SessionTasksService(r3Store, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), r3Sessions, clock);
        r3Session.LoadBlocking();
        r3Session.Settings = r3Settings;
        var r3Settled = new PastSettledStore(r3Store, clock);
        r3Settled.LoadBlocking();
        r3Session.PastSettled = r3Settled;
        r3Session.UseTaskStore(r3Tasks);
        var r3Actions = new TaskActionsService(r3Tasks, r3Session, clock);
        TaskItem? Live3(Guid id) => r3Tasks.Lists.Tasks.FirstOrDefault(item => item.Id == id && item.Task.IsLive)?.Task;

        await r3Actions.AddAsync(R(11), "next one", TaskBin.Next, null, null, null);
        await r3Actions.AddAsync(R(12), "later one", TaskBin.Later, null, null, null);
        await r3Actions.AddAsync(R(13), "to sort one", TaskBin.Sort, null, null, null);
        await Settle3();

        // The strip: a drop moves to Today › Queued with Undo; Undo restores the bin.
        int stripMoved = await TodayStripDrop.MoveToQueuedAsync(r3Actions, r3Tasks, [R(11)]);
        await Settle3();
        Check("r3/strip: a Shelf task dropped on the Today strip moves to Today › Queued", stripMoved == 1 && Live3(R(11))?.Bin == TaskBin.Queued,
            Live3(R(11))?.Bin.ToString() ?? "gone");
        Check("r3/strip: the move is on the undo stack (its toast has Undo)", r3Actions.CanUndo && r3Actions.NextUndoText is not null, r3Actions.NextUndoText ?? "none");
        await r3Actions.UndoAsync();
        await Settle3();
        Check("r3/strip: Undo puts the task back in its bin (Next)", Live3(R(11))?.Bin == TaskBin.Next, Live3(R(11))?.Bin.ToString() ?? "gone");

        // Never into This session around the action cap: fill This session to the cap, then drop on the strip.
        for (int n = 21; n <= 23; n++)
        {
            await r3Actions.AddAsync(R(n), "session " + n, TaskBin.Queued, null, null, null);
        }

        await Settle3();
        TaskMoveOutcome filled = await r3Actions.MoveToSessionAsync([R(21), R(22), R(23)]);
        await Settle3();
        int usedBefore = r3Session.ActionsUsed;
        Check("r3/cap: This session is full (3 of 3) before the strip is used", filled.Moved == 3 && usedBefore == r3Session.ActionCap,
            $"{filled.Moved} {usedBefore}/{r3Session.ActionCap}");
        int intoQueued = await TodayStripDrop.MoveToQueuedAsync(r3Actions, r3Tasks, [R(12), R(13)]);
        await Settle3();
        Check("r3/cap: the strip puts Shelf tasks in Queued, never This session, and This session's actions don't change",
            intoQueued == 2 && Live3(R(12))?.Bin == TaskBin.Queued && Live3(R(13))?.Bin == TaskBin.Queued && r3Session.ActionsUsed == usedBefore
            && !r3Session.Current.Tasks.Any(task => task.Id == R(12) && Live3(R(12))?.Bin == TaskBin.Session),
            $"{intoQueued} {r3Session.ActionsUsed}");
        Check("r3/cap: the strip takes Shelf tasks only (a This session or Queued task isn't moved by it)",
            TodayStripDrop.Movable(r3Tasks.Lists, [R(21), R(12), R(11)]).SequenceEqual([R(11)])
            && await TodayStripDrop.MoveToQueuedAsync(r3Actions, r3Tasks, [R(21)]) == 0 && Live3(R(21))?.Bin == TaskBin.Session);
        Check("r3/cap: the Shelf's columns are To sort, Next and Later only (This session is reached only through its cap's paths)",
            AccountabiliBuddy.App.ViewModels.ShelfViewModel.Bins.SequenceEqual([TaskBin.Sort, TaskBin.Next, TaskBin.Later]));
        string rowsSource = File.ReadAllText(Path.Combine(RepoPaths.Root + "/src/AccountabiliBuddy.App", "ViewModels", "TasksViewModel.Rows.cs")).Replace("\r\n", "\n");
        string columnsSource = File.ReadAllText(Path.Combine(RepoPaths.Root + "/src/AccountabiliBuddy.App", "ViewModels", "TasksViewModel.Columns.cs"));
        Check("r3/cap: a drop into This session still goes through MoveQueuedToSessionAsync (the cap); the strip and ← through TodayStripDrop",
            rowsSource.Contains("case TaskBin.Session:\n                await MoveQueuedToSessionAsync(id);", StringComparison.Ordinal)
            && rowsSource.Contains("TodayStripDrop.MoveToQueuedAsync(actions, store, [id])", StringComparison.Ordinal)
            && columnsSource.Contains("TodayStripDrop.MoveToQueuedAsync(_actions, _store, [row.Id])", StringComparison.Ordinal)
            && !columnsSource.Contains("MoveToSessionAsync", StringComparison.Ordinal));

        // The strip's counts (no timer).
        var strip = new AccountabiliBuddy.App.ViewModels.TodayStripViewModel(_ => Task.CompletedTask, () => { });
        strip.Update("3 ready", 2, 1, 1);
        string idle = strip.CountsText;
        strip.Update("1/3", 2, 1, 0);
        Check("r3/strip: counts read 'This session 3 ready · Queued 2 · Reminders due today 1 · Finished 1'; a 0 is left out (This session never)",
            idle == "This session 3 ready · Queued 2 · Reminders due today 1 · Finished 1" && strip.CountsText == "This session 1/3 · Queued 2 · Reminders due today 1",
            idle + " | " + strip.CountsText);

        // Column order: Ctrl+Alt+←/→, per grouping, stored on this PC and back after a restart.
        var layoutR3 = new TaskLayoutStore(r3Store);
        layoutR3.LoadBlocking();
        string[] bins = ["bin:sort", "bin:next", "bin:later"];
        IReadOnlyList<string> leftOnce = TaskColumnOrder.MovedBy(bins, layoutR3.Current.ColumnOrderOf("bins"), "bin:later", -1)!;
        await layoutR3.SetColumnOrderAsync("bins", leftOnce);
        IReadOnlyList<string> rightOnce = TaskColumnOrder.MovedBy(leftOnce, layoutR3.Current.ColumnOrderOf("bins"), "bin:sort", 1)!;
        await layoutR3.SetColumnOrderAsync("bins", rightOnce);
        Check("r3/order: Ctrl+Alt+← moves Later before Next; Ctrl+Alt+→ moves To sort after Later",
            leftOnce.SequenceEqual(["bin:sort", "bin:later", "bin:next"]) && rightOnce.SequenceEqual(["bin:later", "bin:sort", "bin:next"]),
            string.Join(",", rightOnce));
        Check("r3/order: nothing moves past an end (Ctrl+Alt+← on the first column)", TaskColumnOrder.MovedBy(rightOnce, rightOnce, "bin:later", -1) is null);
        var layoutAfter = new TaskLayoutStore(r3Store);
        layoutAfter.LoadBlocking();
        Check("r3/order: the order survives a restart ('tasks.layout') and orders the bins",
            layoutAfter.Current.ColumnOrderOf("bins")?.SequenceEqual(rightOnce) == true
            && TaskColumnOrder.Apply(bins, key => key, layoutAfter.Current.ColumnOrderOf("bins")).SequenceEqual(rightOnce),
            string.Join(",", layoutAfter.Current.ColumnOrderOf("bins") ?? []));
        Check("r3/order: each grouping keeps its own order (Label untouched by the bins' moves); None has none",
            layoutAfter.Current.ColumnOrderOf("label") is null && TaskColumnOrder.GroupingOf(TaskViewConfig.GroupNone) is null
            && TaskColumnOrder.GroupingOf(TaskViewConfig.GroupTag) == "tag");
        Check("r3/order: a new group lands at the right; a dragged column takes the target's place; a column filtered away keeps its stored place",
            TaskColumnOrder.Apply(["a", "b", "c", "new"], key => key, ["c", "a", "b"]).SequenceEqual(["c", "a", "b", "new"])
            && TaskColumnOrder.MovedOnto(["a", "b", "c"], null, "c", "a")!.SequenceEqual(["c", "a", "b"])
            && TaskColumnOrder.MovedBy(["a", "c"], ["a", "b", "c"], "c", -1)!.SequenceEqual(["c", "b", "a"]));

        // R3 review fixes: a column out of view keeps its slot; a fast second Ctrl+Alt+←/→ builds on the first; leaving Tasks clears a search
        // typed while the Shelf stayed hidden; refused columns don't light up.
        Check("r3fix/order: a column out of view (filtered, an empty group) keeps its stored slot when the shown ones move",
            TaskColumnOrder.MovedBy(["a", "c"], ["a", "b", "c"], "c", -1)!.SequenceEqual(["c", "b", "a"])
            && TaskColumnOrder.MovedOnto(["b", "c"], ["a", "b", "c"], "c", "b")!.SequenceEqual(["a", "c", "b"]));
        Check("r3fix/order: a shown column the stored order doesn't name yet joins at the end, the hidden one stays put",
            TaskColumnOrder.MovedBy(["a", "b", "d"], ["a", "b", "c"], "d", -1)!.SequenceEqual(["a", "d", "c", "b"]));
        IReadOnlyList<string> withHidden = TaskColumnOrder.MovedBy(["label:x", "label:z"], ["label:x", "label:y", "label:z"], "label:z", -1)!;
        Check("r3fix/order: an empty label column that comes back is where it was",
            TaskColumnOrder.Apply(["label:x", "label:y", "label:z"], key => key, withHidden).SequenceEqual(["label:z", "label:y", "label:x"]),
            string.Join(",", withHidden));
        string[] staleShown = ["bin:sort", "bin:next", "bin:later"];
        IReadOnlyList<string> firstMove = TaskColumnOrder.MovedBy(staleShown, null, "bin:later", -1)!;
        IReadOnlyList<string> secondMove = TaskColumnOrder.MovedBy(TaskColumnOrder.Apply(staleShown, key => key, firstMove), firstMove, "bin:later", -1)!;
        Check("r3fix/order: two quick Ctrl+Alt+← before the page rebuilds move the column twice (the stored order applied to the shown keys)",
            secondMove.SequenceEqual(["bin:later", "bin:sort", "bin:next"]), string.Join(",", secondMove));
        string columnsFix = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/ViewModels/TasksViewModel.Columns.cs");
        Check("r3fix/order: the page's shown keys are put in the stored order before a move",
            columnsFix.Split("private List<string> ShownColumnKeys()")[1].Contains("TaskColumnOrder.Apply(shown, key => key, _layout.Current.ColumnOrderOf(grouping))", StringComparison.Ordinal));
        string sessionFix = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/ViewModels/TasksViewModel.Session.cs");
        string tasksLeft = sessionFix.Split("public void TasksLeft()")[1].Split("private void ShelfVisibilityChanged()")[0];
        Check("r3fix/session: leaving Tasks clears a search typed while the Shelf stayed hidden (it can hide and wasn't shown)",
            tasksLeft.Contains("else if (_shelf.CanToggle && Shelf.IsSearching)", StringComparison.Ordinal)
            && tasksLeft.Contains("Shelf.SearchText = string.Empty;", StringComparison.Ordinal));
        string sectionFix = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/Views/TaskSectionView.axaml.cs");
        string rowsFix = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/ViewModels/TasksViewModel.Rows.cs");
        Check("r3fix/drop: label / tag columns refused from elsewhere don't light up; the refusal names the Today strip on Tasks",
            sectionFix.Contains("return TakesDrop(column) ? new DropPlace(column, null, true) : null;", StringComparison.Ordinal)
            && sectionFix.Contains("if (!TakesDrop(section))", StringComparison.Ordinal)
            && rowsFix.Contains("\"Drop it on To sort, Next or Later, or on the Today strip.\"", StringComparison.Ordinal));

        // Never synced, never in a view.
        Check("r3/order: 'tasks.layout' is a device setting (in backups, never synced)",
            AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice(TaskLayoutStore.DocumentKey)
            && !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.SyncedKeys.Contains(TaskLayoutStore.DocumentKey));
        var seen3 = new HashSet<Type>();
        var orderFields = new List<string>();
        void Walk3(Type type, string path)
        {
            if (!seen3.Add(type) || type.Namespace is null || !type.Namespace.StartsWith("AccountabiliBuddy", StringComparison.Ordinal))
            {
                return;
            }

            foreach (System.Reflection.PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                string name = path + "." + property.Name;
                if (property.Name.Contains("Column", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("PageOrder", StringComparison.OrdinalIgnoreCase))
                {
                    orderFields.Add(name);
                }

                Type propertyType = property.PropertyType;
                Walk3(propertyType, name);
                foreach (Type argument in propertyType.IsGenericType ? propertyType.GetGenericArguments() : [])
                {
                    Walk3(argument, name);
                }

                if (propertyType.IsArray && propertyType.GetElementType() is Type element)
                {
                    Walk3(element, name);
                }
            }
        }

        Walk3(typeof(SyncFile), "SyncFile");
        Walk3(typeof(TaskViewConfig), "TaskViewConfig");
        Walk3(typeof(TaskView), "TaskView");
        Check("r3/order: no field of the sync file, a view or its config carries a column or page order", orderFields.Count == 0 && seen3.Count > 5,
            string.Join(", ", orderFields) + $" ({seen3.Count} types walked)");
        Check("r3/order: the stored layout document holds the order (this PC), the views document doesn't",
            (await r3Store.LoadAsync<JsonElement>(TaskLayoutStore.DocumentKey)).GetRawText().Contains("bin:later", StringComparison.Ordinal));

        // In a session: the Shelf hides behind Show the Shelf, shows at full strength, hides again when the user leaves Tasks.
        var shelfShown = new TaskShelfVisibility();
        bool planning = shelfShown.IsShown && !shelfShown.Toggle();
        shelfShown.StartSessionLayout(hideShelf: true);
        bool hidden = !shelfShown.IsShown;
        bool toggled = shelfShown.Toggle() && shelfShown.IsShown;
        shelfShown.HideAgain();
        bool hiddenAgain = !shelfShown.IsShown;
        Check("r3/session: planning always shows the Shelf (Show the Shelf does nothing); a session hides it; Show the Shelf shows it; leaving Tasks hides it again",
            planning && hidden && toggled && hiddenAgain);
        shelfShown.StartSessionLayout(hideShelf: false);
        bool settingOff = shelfShown.IsShown && !shelfShown.Toggle();
        shelfShown.StartSessionLayout(hideShelf: true);
        shelfShown.EndSessionLayout();
        Check("r3/session: with Hide the Shelf off it never hides; back to planning shows it", settingOff && shelfShown.IsShown);
        string appSource3 = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/App.axaml.cs");
        string sessionSource3 = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/ViewModels/TasksViewModel.Session.cs");
        Check("r3/session: leaving the Tasks tab calls TasksLeft, which hides a shown Shelf again; Hold to reset does too",
            appSource3.Contains("mainViewModel.Tasks?.TasksLeft();", StringComparison.Ordinal)
            && sessionSource3.Contains("public void TasksLeft()", StringComparison.Ordinal)
            && sessionSource3.Split("public void TasksLeft()")[1].Split("ShelfVisibilityChanged();")[0].Contains("_shelf.HideAgain();", StringComparison.Ordinal)
            && sessionSource3.Split("public void ResetSessionView()")[1].Split("_densityPick = null;")[0].Contains("_shelf.HideAgain();", StringComparison.Ordinal));

        // Options (board Tasks-PC-Options).
        var opened3 = new List<AccountabiliBuddy.App.ViewModels.SettingsSection>();
        var optionsR3 = AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Tasks(
            new AccountabiliBuddy.App.ViewModels.TasksOptionsState(
                false, noopR3, noopR3, [new AccountabiliBuddy.App.ViewModels.TaskMenuEntry("Your order", noopR3, IsChecked: true)], "Your order",
                AccountabiliBuddy.App.Services.Tasks.TaskLabelStyle.UnderTask, null, false, null,
                [new AccountabiliBuddy.App.ViewModels.TaskMenuEntry("Saved views", IsHeading: true)], "★ Default", false, noopR3, false, null, false, null),
            opened3.Add);
        optionsR3[^1].Command?.Execute(null);
        string optionHeaders = string.Join("|", optionsR3.Where(entry => !entry.IsSeparator).Select(entry => entry.Header));
        // Stale since 556a8582 (Tasks redesign 4a, O1, O2): Group by is the header's toggle, Rows Comfortable / Compact are one Rows entry with segments,
        // Sort comes first, History went (item 6 merged it into the Archive); this state has no Layout, label dot, fade or number rows.
        Check("r3/options: Sort ›, Rows Comfortable / Compact │ Views ›, Expand all bins │ Tasks settings ›",
            optionHeaders == "Sort|Rows|Views|Expand all bins|Tasks settings"
            && optionsR3.First(entry => entry.Header == "Rows").Segments is { } rowSegments && rowSegments.Select(entry => entry.Header).SequenceEqual(["Comfortable", "Compact"])
            && optionsR3.Count(entry => entry.IsSeparator) == 3,
            optionHeaders);
        Check("r3/options: Views reads '★ Default', Sort 'Your order'; the last row opens Settings › Tasks (History left the menu: the Archive replaced it, 24d97931)",
            optionsR3.First(entry => entry.Header == "Views") is { Value: "★ Default", Children.Count: > 0 }
            && optionsR3.First(entry => entry.Header == "Sort") is { Value: "Your order", Children.Count: > 0 }
            && optionsR3.All(entry => entry.Header != "History")
            && opened3.SequenceEqual([AccountabiliBuddy.App.ViewModels.SettingsSection.Tasks]));
        var expandedOptions = AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Tasks(
            new AccountabiliBuddy.App.ViewModels.TasksOptionsState(
                true, noopR3, noopR3, [], null, AccountabiliBuddy.App.Services.Tasks.TaskLabelStyle.UnderTask, null, false, null, [], null, true, noopR3, false, null, false, null),
            _ => { });
        Check("r3/options: expanded reads 'Collapse all bins'; Compact ticked; no History without the task list",
            expandedOptions.Any(entry => entry.Header == "Collapse all bins")
            && expandedOptions.First(entry => entry.Header == "Rows").Segments is { } expandedRows && expandedRows.Any(entry => entry is { Header: "Compact", IsChecked: true })
            && expandedOptions.All(entry => entry.Header != "History"));
    }
}
