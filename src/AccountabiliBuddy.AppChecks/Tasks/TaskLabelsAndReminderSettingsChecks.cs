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

/// <summary>M7 task 2 to the M7 review fixes: the Labels screen, Alerts > Task reminders and "ring on", label sync fixes, during a focus session, the view chooser, the assistant's flow, ring devices confirmed.</summary>
internal static class TaskLabelsAndReminderSettingsChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var wait = w.Wait;
        Guid Q(int n) => Guid.Parse($"dddddddd-0000-0000-0000-{n:D12}");
        Guid pc = Q(1), phoneA = Q(2), phoneB = Q(3), otherPc = Q(4);
        async Task Settle8() => await Task.Delay(150);
        string dir8 = DataDirGuard.NewFolder("appdb8");
        var db8 = new LocalDatabase(dir8);
        var store8 = new SqliteJsonDocumentStore(db8, clock);
        var config8 = new ConfigurationService(new SqliteProfileStore(db8, clock), store8, clock);
        var sessions8 = new SessionController(new SessionEngine(clock), config8, clock);
        var settings8 = new TaskSettingsService(store8, clock, sessions8, () => wait);
        settings8.LoadBlocking();
        var taskStore8 = new TaskStore(store8, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => pc };
        taskStore8.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var sessionTasks8 = new SessionTasksService(store8, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), sessions8, clock);
        sessionTasks8.LoadBlocking();
        sessionTasks8.Settings = settings8;
        var settled8 = new PastSettledStore(store8, clock);
        settled8.LoadBlocking();
        sessionTasks8.PastSettled = settled8;
        sessionTasks8.UseTaskStore(taskStore8);
        var actions8 = new TaskActionsService(taskStore8, sessionTasks8, clock);
        var labels8 = new TaskLabelService(taskStore8, sessionTasks8);
        var account8 = new TaskAccountSettingsService(taskStore8);
        var remSettings8 = new TaskReminderSettingsService(store8);
        remSettings8.LoadBlocking();
        var reminders8 = new TaskReminderService(taskStore8, remSettings8, store8, clock) { Actions = actions8 };
        reminders8.LoadBlocking();
        TaskLabel? Label8(Guid id) => taskStore8.Lists.Labels.Select(item => item.Label).FirstOrDefault(label => label.Id == id);
        TaskItem? Live8(Guid id) => taskStore8.Lists.Tasks.FirstOrDefault(item => item.Id == id && item.Task.IsLive)?.Task;
        IReadOnlyList<TaskRingDevice> ringDevices =
        [
            new(pc, "Work PC", true, true, "This PC"), new(phoneA, "Pixel 8", false, false, "Synced 1 min ago"),
            new(phoneB, "Old phone", false, false, "Last synced 3 days ago"), new(otherPc, "Home desktop", true, false, "Synced 5 min ago"),
        ];

        Guid? work = await labels8.AddAsync("Work", labels8.NextColor());
        Check("m7t2/labels: a new label from the screen, in the set's first colour, through the task list",
            work == TaskLabel.IdFor("Work") && Label8(work!.Value)?.Color == TaskLabelColors.Set[0] && labels8.NextColor() == TaskLabelColors.Set[1]);
        Check("m7t2/labels: the session list's categories see it", sessionTasks8.Categories.Any(category => category.Name == "Work"));
        Guid? home = await labels8.AddAsync("Home", "rgba(10,20,30,0.5)");
        await actions8.AddAsync(Q(11), "labelled task", TaskBin.Queued, work, null, null);
        await actions8.AddAsync(Q(12), "another", TaskBin.Later, work, null, null);
        await Settle8();
        Check("m7t2/labels: use count", labels8.UseCount(work!.Value) == 2 && labels8.UseCount(home!.Value) == 0, labels8.UseCount(work.Value).ToString());
        Check("m7t2/labels: a taken name is refused and nothing changes", await labels8.RenameAsync(home!.Value, "work") == TaskLabelNameCheck.Taken && Label8(home.Value)?.Name == "Home");
        await labels8.SetRingOnAsync(work.Value, [pc, otherPc]);
        await labels8.RecolourAsync(work.Value, "rgba(47,107,234,0.6)");
        Check("m7t2/labels: rings on and an rgba colour are stored on the label", Label8(work.Value) is { Color: "rgba(47,107,234,0.6)", RingOn.Count: 2 });
        Check("m7t2/labels: a rename goes through and keeps the id, the colour and rings on",
            await labels8.RenameAsync(work.Value, "Office") == TaskLabelNameCheck.Fine && Label8(work.Value) is { Name: "Office", Color: "rgba(47,107,234,0.6)", RingOn.Count: 2 }
            && Live8(Q(11))?.LabelId == work.Value, $"{Label8(work.Value)?.Name} {Label8(work.Value)?.Color} {Label8(work.Value)?.RingOn?.Count}");

        // The screen's view models.
        var screen = new AccountabiliBuddy.App.ViewModels.LabelsViewModel(labels8, () => ringDevices);
        Check("m7t2/screen: one row per label, the count", screen.Rows.Count == 2 && screen.CountText == "2 labels" && screen.Rows[0].CountText == "2 tasks"
            && screen.Rows[0].DeleteText == "Delete · 2 tasks become No label", $"{screen.Rows.Count} {screen.CountText} {screen.Rows[0].CountText}");
        Check("m7t2/screen: the ring text names the devices that ring (PCs always)", screen.Rows[0].RingText == "Work PC, Home desktop" && screen.Rows[1].RingText == "All devices",
            screen.Rows[0].RingText);
        screen.NewName = "home";
        Check("m7t2/screen: a new name that is taken shows red", screen.IsNewNameTaken);
        screen.NewName = "Errands";
        await screen.AddCommand.ExecuteAsync(null);
        screen.Refresh();
        Check("m7t2/screen: Enter adds the new label in the colour shown", screen.Rows.Count == 3 && labels8.Labels.Any(label => label.Name == "Errands" && label.Color == TaskLabelColors.Set[1])
            && screen.NewName.Length == 0);
        var officeRow = screen.Rows.First(row => row.Id == work.Value);
        officeRow.Name = "HOME";
        Check("m7t2/screen: a taken name being typed shows red", officeRow.IsNameBad);
        await officeRow.SaveNameCommand.ExecuteAsync(null);
        Check("m7t2/screen: a taken name isn't saved (put back)", officeRow.Name == "Office" && Label8(work.Value)?.Name == "Office");
        var homeRow = screen.Rows.First(row => row.Id == home.Value);
        homeRow.RingChoices.First(choice => choice.Device.Id == pc).IsOn = false;
        Check("m7t2/screen: this PC can't be turned off for a label (nothing stored)", Label8(home.Value)?.RingOn is null);
        homeRow.RingChoices.First(choice => choice.Device.Id == phoneB).IsOn = false;
        await Settle8();
        Check("m7t2/screen: a phone turned off: the label rings on the others", Label8(home.Value)?.RingOn is { } homeRing && !homeRing.Contains(phoneB) && homeRing.Contains(phoneA)
            && homeRow.RingText == "Work PC, Pixel 8, Home desktop", homeRow.RingText);
        homeRow.RingChoices.First(choice => choice.Device.Id == phoneA).IsOn = false;
        await Settle8();
        Check("m7t2/screen: a second switch in the same open list starts from the first", Label8(home.Value)?.RingOn is { } homeRing2 && !homeRing2.Contains(phoneA) && !homeRing2.Contains(phoneB));
        homeRow.RingChoices.First(choice => choice.Device.Id == phoneA).IsOn = true;
        homeRow.RingChoices.First(choice => choice.Device.Id == phoneB).IsOn = true;
        await Settle8();
        Check("m7t2/screen: all on again stores every device (none)", Label8(home.Value)?.RingOn is null);
        Check("m7t2/text: per-label summary", TaskRingText.PerLabel(labels8.Labels, ringDevices) == "Office: Work PC, Home desktop", TaskRingText.PerLabel(labels8.Labels, ringDevices));

        officeRow.AskDeleteCommand.Execute(null);
        Check("m7t2/screen: delete asks first", officeRow.IsConfirmingDelete && Label8(work.Value)?.IsLive == true);
        await officeRow.DeleteCommand.ExecuteAsync(null);
        await Settle8();
        Check("m7t2/labels: delete leaves its tasks with No label, the label a tombstone", Label8(work.Value)?.IsLive == false && Live8(Q(11))?.LabelId is null && Live8(Q(12))?.LabelId is null);
        screen.Refresh();
        Check("m7t2/screen: the deleted label's row goes", screen.Rows.All(row => row.Id != work.Value) && screen.CountText == "2 labels");
        Guid? workAgain = await labels8.AddAsync("Work", labels8.NextColor());
        Check("m7del/app: the deleted label added again from the screen: same id, every device, ring stamp by this PC at the revive",
            workAgain == work && Label8(work.Value) is { IsLive: true, RingOn: null } again && again.RingOnStamp?.By == pc && again.RingOnStamp.At == again.EditedAt);
        await labels8.DeleteAsync(work.Value);
        await Settle8();

        // Test rings: made-up tasks, nothing written.
        string before8 = taskStore8.Lists.Signature();
        reminders8.RingSamples(TaskReminderSamples.Six(labels8.Labels, clock.GetUtcNow()));
        Check("m7t2/test: Ring 6 puts six test reminders up first", reminders8.Pending.Count == 6 && reminders8.Pending.All(entry => reminders8.TaskOf(entry.TaskId) is { } t && t.Title.StartsWith("Test reminder")));
        await reminders8.DismissAsync(reminders8.Pending[0]);
        await reminders8.SnoozeAsync(reminders8.Pending[0], clock.GetUtcNow().AddMinutes(5));
        bool moved8 = await reminders8.StartAsync(reminders8.Pending[0]);
        Check("m7t2/test: their buttons only close them (3 left), Start moves nothing", reminders8.Pending.Count == 3 && !moved8);
        reminders8.RingSamples(TaskReminderSamples.CantMiss(labels8.Labels, clock.GetUtcNow()));
        Check("m7t2/test: Can't miss replaces the samples still up, and rings as a Can't miss", reminders8.Pending.Count == 1 && reminders8.Pending[0].CantMiss);
        Guid sampleId = reminders8.Pending[0].TaskId;
        reminders8.RingTimedOut(reminders8.Pending[0]);
        Check("m7t2/test: nothing was written to the task list, and a closed sample is gone", taskStore8.Lists.Signature() == before8 && reminders8.TaskOf(sampleId) is null
            && reminders8.Pending.Count == 0);

        // Alerts › Task reminders.
        var alerts = new AccountabiliBuddy.App.ViewModels.TaskReminderAlertsViewModel(remSettings8, reminders8, account8, labels8, () => ringDevices);
        Check("m7t2/alerts: the defaults show (70%, rising, protect 5 s, stop 10 min, toast)", alerts.Volume == 70 && alerts.RisingVolume && alerts.ProtectIndex == 1
            && alerts.StopAfterIndex == 2 && alerts.DisplayIndex == 0 && alerts.ShortcutsText.Contains("9:00 AM") && alerts.Devices.Count == 4);
        alerts.Volume = 55;
        alerts.DisplayIndex = 1;
        alerts.ProtectIndex = 2;
        alerts.StopAfterIndex = 0;
        alerts.RingEvenWhenMuted = true;
        alerts.RisingVolume = false;
        await Settle8();
        TaskReminderSettings r8 = remSettings8.Current;
        Check("m7t2/alerts: each row saves at once", r8.Volume == 55 && r8.Display == TaskReminderDisplay.FullScreen && r8.DismissProtectSeconds == 10
            && r8.StopAfterMinutes == 1 && r8.RingEvenWhenMuted && !r8.RisingVolume, JsonSerializer.Serialize(r8, SyncJson.Options));
        alerts.EditShortcutsCommand.Execute(null);
        alerts.ShortcutEdits[0].TimeText = "7pm";
        await alerts.SaveShortcutsCommand.ExecuteAsync(null);
        Check("m7t2/alerts: the shortcuts editor saves the three", remSettings8.Current.Shortcuts[0].Time == new TimeOnly(19, 0) && !alerts.IsEditingShortcuts);
        alerts.EditShortcutsCommand.Execute(null);
        TimeOnly kept = remSettings8.Current.Shortcuts[1].Time;
        alerts.ShortcutEdits[1].TimeText = "nonsense";
        await alerts.SaveShortcutsCommand.ExecuteAsync(null);
        Check("m7t2/alerts: a shortcut that isn't a time isn't saved", alerts.IsEditingShortcuts && remSettings8.Current.Shortcuts[1].Time == kept);
        alerts.Devices.First(choice => choice.Device.Id == pc).IsOn = false;
        Check("m7t2/alerts: this PC can't be turned off (said, nothing stored)", alerts.NoticeText == "This PC always rings for its own reminders" && account8.RingOn is null
            && account8.Current.RingOnStamp is null);
        alerts.Devices.First(choice => choice.Device.Id == otherPc).IsOn = false;
        Check("m7t2/alerts: another PC can't be turned off either", alerts.NoticeText == "A PC always rings for its own reminders" && account8.RingOn is null);
        alerts.Devices.First(choice => choice.Device.Id == phoneA).IsOn = false;
        await Settle8();
        Check("m7t2/alerts: a phone turned off: the account's list names the other phones only (synced part)", account8.RingOn is { } ring8 && !ring8.Contains(phoneA)
            && ring8.Contains(phoneB) && !ring8.Contains(pc) && !ring8.Contains(otherPc) && taskStore8.Lists.Account?.RingOnStamp?.By == pc && alerts.NoticeText.Length == 0);
        alerts.Load();
        Check("m7t2/alerts: the switch reads the stored list", !alerts.Devices.First(choice => choice.Device.Id == phoneA).IsOn && alerts.Devices.First(choice => choice.Device.Id == phoneB).IsOn);
        Check("m7t2/alerts: test rings stay in development builds only (this is Debug)", alerts.ShowsDevTests);
        string sig8 = taskStore8.Lists.Signature();
        alerts.RingOneCommand.Execute(null);
        Check("m7t2/alerts: Ring one shows one test reminder and writes nothing", reminders8.Pending.Count == 1 && taskStore8.Lists.Signature() == sig8);

        // ---- M7 label sync fixes ----
        // 1. Another phone linked later: all phones on again is every device, and the text never says "All devices" for a list.
        IReadOnlyList<TaskRingDevice> grown = [.. ringDevices, new(Q(5), "New phone", false, false, "Synced now"), new(Q(6), "New PC", true, false, "Synced now")];
        var alertsGrown = new AccountabiliBuddy.App.ViewModels.TaskReminderAlertsViewModel(remSettings8, reminders8, account8, labels8, () => grown);
        Check("m7fix/app: with a list, the text names the devices that ring (a later phone isn't one)",
            TaskRingText.For(account8.RingOn, grown) == "Work PC, Old phone, Home desktop, New PC", TaskRingText.For(account8.RingOn, grown));
        alertsGrown.Devices.First(choice => choice.Device.Id == phoneA).IsOn = true;
        await Settle8();
        Check("m7fix/app: the phone back on with another PC and phone linked since: the new phone was off, so the list stays",
            account8.RingOn is { } grownRing && grownRing.Contains(phoneA) && !grownRing.Contains(Q(5)) && !grownRing.Contains(Q(6)));
        alertsGrown.Load();
        alertsGrown.Devices.First(choice => choice.Device.Id == Q(5)).IsOn = true;
        await Settle8();
        Check("m7fix/app: every phone on again: every device (none), whatever PCs joined", account8.RingOn is null && account8.Current.RingOnStamp is not null);
        Check("m7fix/app: no list reads All devices", TaskRingText.For(null, grown) == "All devices");

        // 2. A label's rings on is stamped by this PC through the screen's path.
        Guid? stampedLabel = await labels8.AddAsync("Stamped", labels8.NextColor());
        await labels8.SetRingOnAsync(stampedLabel!.Value, [phoneA]);
        Check("m7fix/app: the label's rings on carries its own stamp (this PC, now)",
            Label8(stampedLabel.Value)?.RingOnStamp is { } ringStamp && ringStamp.By == pc && ringStamp.At == clock.GetUtcNow());
        var labelRow = new AccountabiliBuddy.App.ViewModels.LabelsViewModel(labels8, () => grown).Rows.First(row => row.Id == stampedLabel.Value);
        labelRow.RingChoices.First(choice => choice.Device.Id == Q(6)).IsOn = false;
        await Settle8();
        Check("m7fix/app: a PC switch on a label changes nothing", TaskRingDevices.Same(Label8(stampedLabel.Value)?.RingOn, [phoneA]));
        foreach (var phoneChoice in labelRow.RingChoices.Where(choice => !choice.Device.IsPc))
        {
            phoneChoice.IsOn = true;
        }

        await Settle8();
        Check("m7fix/app: every phone on for the label: every device (none)", Label8(stampedLabel.Value)?.RingOn is null && labelRow.RingText == "All devices");

        // The device list from the Devices & sync rows.
        var rows8 = new List<AccountabiliBuddy.App.ViewModels.DeviceRowViewModel>
        {
            new("Work PC", "This PC", "", "", AccountabiliBuddy.App.ViewModels.DeviceSyncState.ThisDevice, "This PC"),
            new("Pixel 8", "Phone", "", "", AccountabiliBuddy.App.ViewModels.DeviceSyncState.UpToDate, "Up to date", Age: TimeSpan.FromMinutes(1), DeviceKey: phoneA.ToString()),
            new("Watch", "Watch", "", "", AccountabiliBuddy.App.ViewModels.DeviceSyncState.UpToDate, "", Indented: true, DeviceKey: "companion:Watch"),
            new("Gone (removed)", "PC", "", "", AccountabiliBuddy.App.ViewModels.DeviceSyncState.Removed, "Removed"),
            new("Home desktop", "PC", "", "", AccountabiliBuddy.App.ViewModels.DeviceSyncState.Behind, "Behind", Age: TimeSpan.FromDays(2), DeviceKey: otherPc.ToString()),
        };
        IReadOnlyList<TaskRingDevice> fromRows = AccountabiliBuddy.App.ViewModels.TaskRingDeviceList.From(rows8, pc);
        Check("m7t2/devices: this PC first, PCs and phones in the group (no watch, no removed device), with a status line",
            fromRows.Count == 3 && fromRows[0] is { IsThisPc: true, IsPc: true } && fromRows[0].Id == pc && fromRows[1] is { Name: "Pixel 8", IsPc: false }
            && fromRows[1].Status.StartsWith("Synced") && fromRows[2] is { IsPc: true } && fromRows[2].Status.StartsWith("Last synced"),
            string.Join(" | ", fromRows.Select(device => device.Name + ":" + device.Status)));

        // ---- M7 task 3: During a focus session, the view chooser, the assistant's flow, ring devices confirmed ----
        string dir9 = DataDirGuard.NewFolder("appdb9");
        var db9 = new LocalDatabase(dir9);
        var store9 = new SqliteJsonDocumentStore(db9, clock);
        bool inSession9 = false;
        var rem9 = new TaskReminderSettingsService(store9, clock, () => inSession9, () => wait);
        rem9.LoadBlocking();
        Check("m7t3/during: the default is wait until the session ends", rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd);
        await rem9.UpdateAsync(current => current with { DuringSession = TaskReminderDuringSession.RemindQuietly, Volume = 40 });
        Check("m7t3/during: UpdateAsync never changes it (the other fields save)", rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd && rem9.Current.Volume == 40);
        inSession9 = true;
        Check("m7t3/during: Remind quietly during a session is refused, nothing waits",
            !await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly) && rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd
            && rem9.Current.PendingDuringSession is null);
        inSession9 = false;
        DateTimeOffset asked9 = clock.GetUtcNow();
        Check("m7t3/during: Remind quietly with no session waits the looser-change wait",
            await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly) && rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd
            && rem9.Current.PendingDuringSession == TaskReminderDuringSession.RemindQuietly && rem9.Current.PendingDuringSessionFrom == asked9 + wait);
        clock.Now = clock.Now.AddMinutes(1);
        Check("m7t3/during: asked again while waiting: the wait keeps its time",
            await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly) && rem9.Current.PendingDuringSessionFrom == asked9 + wait);
        var rem9b = new TaskReminderSettingsService(store9, clock, () => inSession9, () => wait);
        rem9b.LoadBlocking();
        Check("m7t3/during: the wait survives a restart (kept in the document)", rem9b.Current.PendingDuringSession == TaskReminderDuringSession.RemindQuietly
            && rem9b.Current.PendingDuringSessionFrom == asked9 + wait);
        rem9.ApplyPendingIfReady();
        Check("m7t3/during: before the wait ends nothing changes", rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd);
        clock.Now = asked9 + wait + TimeSpan.FromSeconds(1);
        inSession9 = true;
        rem9.ApplyPendingIfReady();
        await Task.Delay(50);
        Check("m7t3/during: the wait is over but a session runs: still waiting", rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd
            && rem9.Current.PendingDuringSession is not null);
        inSession9 = false;
        rem9.ApplyPendingIfReady();
        await Task.Delay(50);
        Check("m7t3/during: no session after the wait: Remind quietly takes effect", rem9.Current.DuringSession == TaskReminderDuringSession.RemindQuietly
            && rem9.Current.PendingDuringSession is null);
        inSession9 = true;
        Check("m7t3/during: Wait until the session ends (stricter) applies at once, even in a session",
            await rem9.SetDuringSessionAsync(TaskReminderDuringSession.WaitUntilEnd) && rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd);
        inSession9 = false;
        await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly);
        await rem9.SetDuringSessionAsync(TaskReminderDuringSession.WaitUntilEnd);
        Check("m7t3/during: the stricter choice drops a waiting Remind quietly", rem9.Current.PendingDuringSession is null && rem9.Current.PendingDuringSessionFrom is null);

        // The Alerts row.
        var taskStore9 = new TaskStore(store9, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => pc };
        taskStore9.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var account9 = new TaskAccountSettingsService(taskStore9);
        var alerts9 = new AccountabiliBuddy.App.ViewModels.TaskReminderAlertsViewModel(rem9, reminders8, account9, labels8, () => ringDevices) { Clock = clock, LooserWait = () => wait };
        alerts9.Load();
        Check("m7t3/alerts: During a focus session shows Wait until the session ends", alerts9.DuringSessionIndex == 0 && alerts9.DuringSessionChoices[1] == "Remind quietly");
        alerts9.DuringSessionIndex = 1;
        await Task.Delay(100);
        string expectedAt9 = TimeZoneInfo.ConvertTime(clock.GetUtcNow() + wait, TimeZoneInfo.Local).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        Check("m7t3/alerts: Remind quietly waits: the row keeps the current value and says when, in 12-hour time",
            alerts9.DuringSessionIndex == 0 && alerts9.DuringSessionNote.StartsWith("Remind quietly at " + expectedAt9) && alerts9.DuringSessionNote.Contains("10 min"),
            alerts9.DuringSessionNote);
        await rem9.SetDuringSessionAsync(TaskReminderDuringSession.WaitUntilEnd);
        alerts9.Load();
        inSession9 = true;
        alerts9.DuringSessionIndex = 1;
        await Task.Delay(100);
        Check("m7t3/alerts: during a session it is refused, with why", alerts9.DuringSessionIndex == 0 && alerts9.DuringSessionNote.StartsWith("Not during a session"),
            alerts9.DuringSessionNote);
        inSession9 = false;

        // Ringing devices confirmed as shown (the assistant's Next).
        Check("m7t3/ring: a phone in the list: the assistant asks", alerts9.HasPhones && account9.Current.RingOnStamp is null);
        await alerts9.ConfirmRingOnAsync();
        Check("m7t3/ring: Next keeps every device and counts as chosen", account9.RingOn is null && TaskAccountSettingsEdits.IsChosen(account9.Current.RingOnStamp));
        var pcsOnly = new AccountabiliBuddy.App.ViewModels.TaskReminderAlertsViewModel(rem9, reminders8, account9, labels8,
            () => ringDevices.Where(device => device.IsPc).ToList());
        Check("m7t3/ring: PCs only: nothing to ask", !pcsOnly.HasPhones);

        // The view chooser.
        string Local9(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local).ToString("MMM d, yyyy, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        var backupAccount9 = new SyncTaskAccountSettings(TaskView.DeepWorkId, new TaskFieldStamp(clock.GetUtcNow().AddDays(-2), phoneA), "old@example.com",
            new TaskFieldStamp(clock.GetUtcNow().AddDays(-2), phoneA));
        DateTimeOffset backupMade9 = clock.GetUtcNow().AddDays(-1);
        JsonElement tasksPart9 = JsonSerializer.SerializeToElement(new AccountabiliBuddy.App.Services.Backup.TaskListsExport(null, null, null, null, AccountSettings: backupAccount9), SyncJson.Options);
        var backup9 = new AccountabiliBuddy.App.Services.Backup.BackupContent(backupMade9, "0.1.130", false, null, null, null, null, null, null, Kind: "tasks", Tasks: tasksPart9);
        string plainFile = Path.Combine(dir9, "plain.abbackup");
        string sealedFile = Path.Combine(dir9, "sealed.abbackup");
        File.WriteAllText(plainFile, AccountabiliBuddy.Core.Backup.BackupEnvelope.Seal("{}", AccountabiliBuddy.Core.Backup.BackupProtection.None, null));
        File.WriteAllText(sealedFile, AccountabiliBuddy.Core.Backup.BackupEnvelope.Seal("{}", AccountabiliBuddy.Core.Backup.BackupProtection.Password, "right-password"));
        AccountabiliBuddy.App.Services.Backup.BackupContent Read9(string text, string? password)
        {
            if (AccountabiliBuddy.App.Services.Backup.BackupService.Inspect(text) == AccountabiliBuddy.Core.Backup.BackupProtection.Password && password != "right-password")
            {
                throw new AccountabiliBuddy.Core.Backup.BackupPasswordException("That password doesn't open this backup.");
            }

            return backup9;
        }

        var chooser = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account9, null, Read9, clock);
        Check("m7t3/chooser: nothing in the account yet: Start fresh picked, the account's copy unavailable",
            chooser.IsFreshPicked && !chooser.HasAccountCopy && chooser.AccountText == "Nothing stored in your account yet."
            && chooser.FreshWhat.StartsWith("The Shelf opens with Default"), chooser.AccountText);
        chooser.IsAccountPicked = true;
        Check("m7t3/chooser: the unavailable copy can't be picked", chooser.IsFreshPicked);
        chooser.IsBackupPicked = true;
        Check("m7t3/chooser: Use a backup file without a file: nothing applied, says why", !await chooser.ApplyAsync() && chooser.StatusText.StartsWith("Choose a backup file first")
            && account9.Current.DefaultViewStamp is null);
        chooser.PickBackupFile = () => Task.FromResult<string?>(sealedFile);
        await chooser.ChooseBackupFileCommand.ExecuteAsync(null);
        Check("m7t3/chooser: a password-protected backup asks for its password", chooser.NeedsPassword && chooser.BackupText.Contains("password-protected"), chooser.BackupText);
        chooser.Password = "wrong";
        await chooser.OpenWithPasswordCommand.ExecuteAsync(null);
        Check("m7t3/chooser: a wrong password: still asking, says why", chooser.NeedsPassword && chooser.BackupText.Contains("doesn't open"), chooser.BackupText);
        chooser.Password = "right-password";
        await chooser.OpenWithPasswordCommand.ExecuteAsync(null);
        Check("m7t3/chooser: the right password opens it: its times in 12-hour local time, what it sets",
            !chooser.NeedsPassword && chooser.IsBackupPicked
            && chooser.BackupText == $"Backup made {Local9(backupMade9)} · chosen {Local9(clock.GetUtcNow().AddDays(-2))}."
            && chooser.BackupWhat.StartsWith("The Shelf opens with") && chooser.BackupWhat.Contains("a calendar you picked"),
            chooser.BackupText + " | " + chooser.BackupWhat);
        Check("m7t3/chooser: Apply makes the backup's copy the account's, as a choice made now",
            await chooser.ApplyAsync() && account9.DefaultViewId == TaskView.DeepWorkId && account9.PickedCalendarId == "old@example.com"
            && account9.Current.DefaultViewStamp?.At == clock.GetUtcNow() && account9.Current.DefaultViewStamp?.By == pc);
        var chooser2 = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account9, null, Read9, clock);
        Check("m7t3/chooser: with a copy in the account it is picked first, with when it was chosen",
            chooser2.IsAccountPicked && chooser2.HasAccountCopy && chooser2.AccountText == $"Chosen {Local9(clock.GetUtcNow())}.", chooser2.AccountText);
        chooser2.PickBackupFile = () => Task.FromResult<string?>(plainFile);
        await chooser2.ChooseBackupFileCommand.ExecuteAsync(null);
        Check("m7t3/chooser: a backup without a password opens at once", !chooser2.NeedsPassword && chooser2.IsBackupPicked && chooser2.BackupText.StartsWith("Backup made"));
        clock.Now = clock.Now.AddMinutes(5);
        chooser2.IsFreshPicked = true;
        Check("m7t3/chooser: Start fresh: the built-in Default view and no picked calendar for the account, still a choice (set up)",
            await chooser2.ApplyAsync() && account9.DefaultViewId is null && account9.PickedCalendarId is null
            && TaskAccountSettingsEdits.IsChosen(account9.Current.DefaultViewStamp) && chooser2.StatusText.StartsWith("Done."), chooser2.StatusText);
        var noTasksPart = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account9, null,
            (_, _) => new AccountabiliBuddy.App.Services.Backup.BackupContent(backupMade9, "0.1.130", false, null, null, null, null, null, null, Kind: "history"), clock)
        { PickBackupFile = () => Task.FromResult<string?>(plainFile) };
        await noTasksPart.ChooseBackupFileCommand.ExecuteAsync(null);
        Check("m7t3/chooser: a backup without Tasks view settings says so and applies nothing",
            noTasksPart.BackupText.Contains("holds no Tasks view settings") && !await noTasksPart.ApplyAsync(), noTasksPart.BackupText);

        // The assistant's flow.
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.AssistantStep> quick9 = AccountabiliBuddy.App.Services.Setup.AssistantFlow.Steps(true, true, true, false, false,
            hasRestore: true, hasTaskList: true, ringChoice: true);
        Check("m7t3/flow: the first run asks for the view after linking and restoring; no ring question without joining",
            quick9.SequenceEqual([AccountabiliBuddy.App.ViewModels.AssistantStep.ComputerType, AccountabiliBuddy.App.ViewModels.AssistantStep.LinkFirst,
                AccountabiliBuddy.App.ViewModels.AssistantStep.Restore, AccountabiliBuddy.App.ViewModels.AssistantStep.TaskViewChooser,
                AccountabiliBuddy.App.ViewModels.AssistantStep.Guidance, AccountabiliBuddy.App.ViewModels.AssistantStep.Goal, AccountabiliBuddy.App.ViewModels.AssistantStep.Done]),
            string.Join(",", quick9));
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.AssistantStep> joined9 = AccountabiliBuddy.App.Services.Setup.AssistantFlow.Steps(true, true, true, false, true,
            hasTaskList: true, ringChoice: true);
        Check("m7t3/flow: joined a group with a phone: which devices ring follows the view",
            joined9.SkipWhile(step => step != AccountabiliBuddy.App.ViewModels.AssistantStep.TaskViewChooser).Take(2)
                .SequenceEqual([AccountabiliBuddy.App.ViewModels.AssistantStep.TaskViewChooser, AccountabiliBuddy.App.ViewModels.AssistantStep.TaskRingDevices]),
            string.Join(",", joined9));
        Check("m7t3/flow: without the task list neither page",
            !AccountabiliBuddy.App.Services.Setup.AssistantFlow.Steps(true, true, true, false, true, ringChoice: true)
                .Any(step => step is AccountabiliBuddy.App.ViewModels.AssistantStep.TaskViewChooser or AccountabiliBuddy.App.ViewModels.AssistantStep.TaskRingDevices));
        Check("m7t3/flow: the full setup has none of the four Tasks pages (they come as new features)",
            !AccountabiliBuddy.App.Services.Setup.AssistantFlow.Steps(false, true, true, true, false, hasTaskList: true, ringChoice: true)
                .Any(step => step is AccountabiliBuddy.App.ViewModels.AssistantStep.TasksRedesign or AccountabiliBuddy.App.ViewModels.AssistantStep.TaskViewChooser
                    or AccountabiliBuddy.App.ViewModels.AssistantStep.TaskRingDevices or AccountabiliBuddy.App.ViewModels.AssistantStep.TaskCalendarExport));

        // ---- M7 milestone review fixes ----
        string dir10 = DataDirGuard.NewFolder("appdb10");
        var db10 = new LocalDatabase(dir10);
        var store10 = new SqliteJsonDocumentStore(db10, clock);
        var taskStore10 = new TaskStore(store10, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector(), clock) { SelfId = () => pc };
        taskStore10.ActivateBlocking(
            AccountabiliBuddy.Core.Tasks.TaskMigration.Run(new AccountabiliBuddy.Core.Tasks.TaskMigrationInput([], [], [], [], [], [], null, clock.GetUtcNow(), TimeZoneInfo.Local, true)),
            new Dictionary<Guid, Guid>());
        var account10 = new TaskAccountSettingsService(taskStore10);

        // 1: Start fresh over an empty account writes nothing (a stamp made now would reset the group's choice once linked).
        var fresh10 = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account10, null, Read9, clock);
        Check("m7rev/fresh: Start fresh with nothing in the account: applied, nothing written, no stamp",
            fresh10.IsFreshPicked && await fresh10.ApplyAsync() && !fresh10.LastApplyWrote && account10.Current.DefaultViewStamp is null
            && account10.Current.PickedCalendarStamp is null && fresh10.StatusText.StartsWith("Done."));
        await account10.SetDefaultViewAsync(TaskView.DeepWorkId);
        var fresh10b = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account10, null, Read9, clock) { IsFreshPicked = true };
        Check("m7rev/fresh: with a copy in the account, Start fresh is a real choice (written)",
            await fresh10b.ApplyAsync() && fresh10b.LastApplyWrote && account10.DefaultViewId is null && TaskAccountSettingsEdits.IsChosen(account10.Current.DefaultViewStamp));
        var settingsChooser = new AccountabiliBuddy.App.ViewModels.TaskViewChooserViewModel(account10, null, Read9, clock)
        { PickBackupFile = () => Task.FromResult<string?>(sealedFile) };
        await settingsChooser.ChooseBackupFileCommand.ExecuteAsync(null);
        settingsChooser.Password = "typed";
        settingsChooser.Forget();
        Check("m7rev/chooser: Cancel forgets the file, its password and its copy", settingsChooser.Password.Length == 0 && !settingsChooser.NeedsPassword
            && settingsChooser.BackupText == "No file chosen yet." && !settingsChooser.IsBackupPicked);
        await settingsChooser.ChooseBackupFileCommand.ExecuteAsync(null);
        settingsChooser.Password = "right-password";
        await settingsChooser.OpenWithPasswordCommand.ExecuteAsync(null);
        await settingsChooser.ApplyAsync();
        Check("m7rev/chooser: after Apply the password is gone", settingsChooser.Password.Length == 0 && account10.DefaultViewId == TaskView.DeepWorkId);

        // 2: a waiting looser change can be cancelled.
        var page10 = new AccountabiliBuddy.App.ViewModels.TaskSettingsViewModel(settings8, rem9, null, null, null, clock) { LooserWait = () => wait };
        await settings8.SetSessionActionsAsync(settings8.Current.SessionActions + 1);
        page10.Load();
        Check("m7rev/cancel: a larger number waits", page10.HasActionsPending && settings8.Current.PendingSessionActions is not null);
        await page10.CancelPendingCommand.ExecuteAsync("actions");
        Check("m7rev/cancel: Cancel this change drops it, the value in effect stays", !page10.HasActionsPending && settings8.Current.PendingSessionActions is null);
        await settings8.SetStepAwayAsync(StepAwayTimer.PauseTimer);
        await settings8.SetSessionViewAsync(SessionTaskView.Grouped);
        page10.Load();
        await page10.CancelPendingCommand.ExecuteAsync("stepAway");
        await page10.CancelPendingCommand.ExecuteAsync("view");
        Check("m7rev/cancel: step away and session view too", settings8.Current.PendingStepAway is null && settings8.Current.PendingSessionView is null
            && !page10.HasStepAwayPending && !page10.HasSessionViewPending);
        await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly);
        alerts9.Load();
        Check("m7rev/cancel: a waiting Remind quietly offers Cancel", alerts9.HasDuringSessionPending);
        await alerts9.CancelDuringSessionCommand.ExecuteAsync(null);
        Check("m7rev/cancel: Cancel drops the waiting Remind quietly", rem9.Current.PendingDuringSession is null && !alerts9.HasDuringSessionPending
            && rem9.Current.DuringSession == TaskReminderDuringSession.WaitUntilEnd);

        // Nit: changes are one at a time, so a ring setting's save never puts back a waiting change a stricter choice dropped.
        bool keptStricter = true;
        for (int round = 0; round < 20; round++)
        {
            await rem9.SetDuringSessionAsync(TaskReminderDuringSession.RemindQuietly);
            int volume = 20 + round;
            await Task.WhenAll(rem9.UpdateAsync(current => current with { Volume = volume }), rem9.SetDuringSessionAsync(TaskReminderDuringSession.WaitUntilEnd));
            keptStricter &= rem9.Current.PendingDuringSession is null && rem9.Current.Volume == volume;
        }

        Check("m7rev/serial: a ring change and a stricter choice at once: both kept", keptStricter);

        // Nit: Reset/restore says so when a looser value is (still) waiting, also one that was already waiting.
        await settings8.SetSessionActionsAsync(settings8.Current.SessionActions + 1);
        int waitingActions = settings8.Current.PendingSessionActions!.Value;
        string? note10 = await settings8.RestoreAsync(settings8.Current with { SessionActions = waitingActions }, GuidanceMode.Guarding);
        Check("m7rev/reset: an already waiting looser value is still reported", note10?.Contains("countdown") == true, note10 ?? "(null)");
        await page10.CancelPendingCommand.ExecuteAsync("actions");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir10, true); } catch (IOException) { }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir9, true); } catch (IOException) { }
    }
}
