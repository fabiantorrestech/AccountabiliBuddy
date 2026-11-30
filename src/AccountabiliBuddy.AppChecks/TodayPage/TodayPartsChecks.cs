using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services.Today;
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
using CommunityToolkit.Mvvm.Input;
using G = AccountabiliBuddy.Core.Goals;
using System.ComponentModel;
using System.Text.Json;

namespace AccountabiliBuddy.AppChecks.TodayPage;

/// <summary>
/// TD1 (PC): every Today part can be hidden in both layouts; a Show / Hide choice for More today (Options and Settings, stored per
/// device); Daily steps left Today (old layouts read fine) and the one-time "Steps now live in Goals" card.
/// </summary>
internal static class TodayPartsChecks
{
    private static readonly string App = RepoPaths.Root + "/src/AccountabiliBuddy.App/";

    private sealed class FakeSession : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Active { get; private set; }

        public void Set(bool active)
        {
            Active = active;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsSessionActive"));
        }
    }

    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        string Read(string relative) => File.ReadAllText(App + relative).Replace("\r\n", "\n");
        var start = new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.FromHours(-8));
        SyncKey key = SyncKey.FromSecret(Enumerable.Range(1, SyncKey.SecretBytes).Select(i => (byte)i).ToArray());
        var clk = new Clock(start);

        // ------------------------------------------------------------------ 1. hide every part, both layouts
        var host = new GoalSyncDevice("td1a", Guid.Parse("a1000000-0000-0000-0000-00000000000a"), clk, key);
        bool pb = true;
        var layout = new TodayLayoutService(host.Docs, () => pb);
        layout.LoadBlocking();
        Check("td1/hide: nothing is hidden by default (both main parts shown in both layouts)",
            !layout.IsMainHidden(false, TodayMainParts.SessionCard) && !layout.IsMainHidden(false, TodayMainParts.ThisSession)
            && !layout.IsMainHidden(true, TodayMainParts.SessionCard) && !layout.IsMainHidden(true, TodayMainParts.ThisSession));

        var fake = new FakeSession();
        var column = new TodayMainColumnViewModel(fake, () => fake.Active, layout);
        await layout.SetMainHiddenAsync(false, TodayMainParts.SessionCard, true);
        await layout.SetMainHiddenAsync(false, TodayMainParts.ThisSession, true);
        Check("td1/hide: outside a session the session/start card and This session hide; the in-session layout is untouched",
            !column.ShowsSessionCard && !column.ShowsThisSession && !layout.IsMainHidden(true, TodayMainParts.SessionCard)
            && !layout.IsMainHidden(true, TodayMainParts.ThisSession));
        fake.Set(true);
        Check("td1/hide: a session starting switches the column to the in-session layout (both shown again)",
            column.ShowsSessionCard && column.ShowsThisSession);
        await layout.SetMainHiddenAsync(true, TodayMainParts.SessionCard, true);
        Check("td1/hide: in a session each part hides on its own (card hidden, This session still shown)",
            !column.ShowsSessionCard && column.ShowsThisSession);
        await layout.SetMainHiddenAsync(true, TodayMainParts.ThisSession, true);
        Check("td1/hide: in a session both hide; the session ending brings back the outside layout (both hidden there too)",
            !column.ShowsSessionCard && !column.ShowsThisSession && !layout.Current.HiddenInSession.Equals(TodayMainParts.None));
        fake.Set(false);
        Check("td1/hide: and back outside, still hidden", !column.ShowsSessionCard && !column.ShowsThisSession);

        // Every sidebar part Off in both layouts (ProductaBuddy: every part can be off).
        foreach (bool inSession in new[] { false, true })
        {
            foreach (TodayPartInfo info in TodayParts.All)
            {
                await layout.SetPlacementAsync(inSession, info.Key, TodayPartPlacement.Off);
            }
        }

        Check("td1/hide: in ProductaBuddy every sidebar part can be Off in both layouts",
            new[] { false, true }.All(inSession => layout.Parts(inSession).All(choice => layout.EffectivePlacement(choice) == TodayPartPlacement.Off)));
        pb = false;
        bool lunchRefused = !await layout.SetPlacementAsync(false, "lunch-chip", TodayPartPlacement.Off);
        Check("td1/guard: outside ProductaBuddy the lunch chip still draws (a stored Off draws as a chip, Off is refused), with every other part off",
            lunchRefused && layout.Parts(false).Where(choice => choice.Key != "lunch-chip").All(choice => layout.EffectivePlacement(choice) == TodayPartPlacement.Off)
            && layout.EffectivePlacement(layout.Parts(false).First(choice => choice.Key == "lunch-chip")) == TodayPartPlacement.Chip
            && layout.EffectivePlacement(layout.Parts(true).First(choice => choice.Key == "lunch-chip")) == TodayPartPlacement.Chip);
        Check("td1/guard: the rail still carries the lunch chip outside ProductaBuddy while the sidebar is hidden",
            TodayLayoutRules.LunchOnRail(false, false, true) && !TodayLayoutRules.LunchOnRail(false, true, true));
        string todayXaml = Read("Views/TodayView.axaml");
        int noticesFrom = todayXaml.IndexOf("Waits running in the background", StringComparison.Ordinal);
        int noticesTo = todayXaml.IndexOf("Seen while planning:", StringComparison.Ordinal);
        Check("td1/guard: the day's notices (waits, overlay off, errors) are not tied to the hide choices",
            noticesFrom > 0 && noticesTo > noticesFrom && !todayXaml[noticesFrom..noticesTo].Contains("MainColumn", StringComparison.Ordinal));
        Check("td1/hide: Today binds the session card and the task list to the layout, and the shutdown routine still takes the list's slot",
            todayXaml.Contains("x:Name=\"SessionCard\" IsVisible=\"{Binding MainColumn.ShowsSessionCard, FallbackValue=True}\"", StringComparison.Ordinal)
            && todayXaml.Contains("<Binding Path=\"MainColumn.ShowsThisSession\" FallbackValue=\"True\" />", StringComparison.Ordinal)
            && todayXaml.Contains("<Binding Path=\"!ShowsShutdown\" />", StringComparison.Ordinal));

        // Persisted, restart.
        var reloaded = new TodayLayoutService(host.Docs, () => false);
        reloaded.LoadBlocking();
        Check("td1/hide: the hidden parts are stored in 'today.layout' and come back after a restart (both layouts)",
            reloaded.IsMainHidden(false, TodayMainParts.SessionCard) && reloaded.IsMainHidden(false, TodayMainParts.ThisSession)
            && reloaded.IsMainHidden(true, TodayMainParts.SessionCard) && reloaded.IsMainHidden(true, TodayMainParts.ThisSession));
        await reloaded.SetMainHiddenAsync(false, TodayMainParts.SessionCard, false);
        Check("td1/hide: showing one again leaves the other hidden", !reloaded.IsMainHidden(false, TodayMainParts.SessionCard) && reloaded.IsMainHidden(false, TodayMainParts.ThisSession));
        var damaged = JsonDocument.Parse("""{"hiddenOutside":255,"hiddenInSession":-1,"stepsMovedNote":9}""").RootElement;
        var restoreTarget = new TodayLayoutService(host.Docs, () => false);
        restoreTarget.LoadBlocking();
        string? restoreNote = await restoreTarget.RestoreAsync(damaged);
        Check("td1/hide: a backup with odd bits restores with unknown bits dropped",
            restoreNote is null && restoreTarget.Current.HiddenOutside == (TodayMainParts.SessionCard | TodayMainParts.ThisSession)
            && restoreTarget.Current.HiddenInSession == (TodayMainParts.SessionCard | TodayMainParts.ThisSession));

        // Settings rows (the layout being edited).
        var settingsLayout = new TodayLayoutService(host.Docs, () => true);
        settingsLayout.LoadBlocking();
        await settingsLayout.ResetAsync();
        var page = new TodaySettingsViewModel(settingsLayout);
        page.StateIndex = 1;
        page.ShowSessionCard = false;
        await Task.Delay(50);
        bool outsideCardHidden = settingsLayout.IsMainHidden(false, TodayMainParts.SessionCard) && !settingsLayout.IsMainHidden(true, TodayMainParts.SessionCard);
        page.StateIndex = 0;
        bool inSessionRowsShown = page.ShowSessionCard && page.ShowThisSession;
        page.ShowThisSession = false;
        await Task.Delay(50);
        Check("td1/settings: Settings > Today's two main-column rows hide the part in the layout being edited only",
            outsideCardHidden && inSessionRowsShown && settingsLayout.IsMainHidden(true, TodayMainParts.ThisSession) && !settingsLayout.IsMainHidden(false, TodayMainParts.ThisSession));
        string settingsXaml = Read("Views/TodaySettingsView.axaml");
        Check("td1/settings: the 'Always shown' wording is gone and the two rows exist",
            !settingsXaml.Contains("Always shown: the session card", StringComparison.Ordinal)
            && settingsXaml.Contains("IsChecked=\"{Binding ShowSessionCard}\"", StringComparison.Ordinal) && settingsXaml.Contains("IsChecked=\"{Binding ShowThisSession}\"", StringComparison.Ordinal));

        // ------------------------------------------------------------------ 2. ending / stepping away stays in the title bar
        var cfgDb = new LocalDatabase(host.Dir + "-ctl");
        var cfgDocs = new SqliteJsonDocumentStore(cfgDb, clk);
        var config = new ConfigurationService(new SqliteProfileStore(cfgDb, clk), cfgDocs, clk);
        config.LoadBlocking();
        var sessions = new SessionController(new SessionEngine(clk), config, clk);
        var stepAway = new StepAwayService(sessions, new NoIdleDetector(), new NoCursorPosition(), new NoGlobalHotkey(), cfgDocs, clk);
        stepAway.LoadBlocking();
        int endCalls = 0;
        var control = new SessionControlViewModel(sessions, stepAway, new SessionLayoutService(sessions, clk), () => { }, () => { endCalls++; return Task.CompletedTask; });
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        control.Refresh();
        var menu = control.MenuEntries();
        menu[^1].Command?.Execute(null);
        Check("td1/session: with the session card and This session hidden in the in-session layout, the title bar's session control still offers Step away and End session (and End runs the app's end flow)",
            layout.IsMainHidden(true, TodayMainParts.SessionCard) && layout.IsMainHidden(true, TodayMainParts.ThisSession)
            && menu.Any(entry => entry.Header == "Step away") && menu[^1] is { Header: "End session", IsDanger: true } && endCalls == 1,
            string.Join(" | ", menu.Select(entry => entry.Header)));
        bool controlReadsNoLayout = new[] { "ViewModels/SessionControlViewModel.cs", "ViewModels/SessionControlViewModel.Menu.cs", "Views/SessionControlView.axaml" }
            .All(file => !Read(file).Contains("TodayLayout", StringComparison.Ordinal) && !Read(file).Contains("MainColumn", StringComparison.Ordinal));
        Check("td1/session: the session control reads no Today layout (so no layout can hide how to end or step away)", controlReadsNoLayout);

        // ------------------------------------------------------------------ 3. More today: show / hide, stored, reloaded
        var moreLayout = new TodayLayoutService(host.Docs, () => false);
        moreLayout.LoadBlocking();
        await moreLayout.ResetAsync();
        var noop = new RelayCommand(() => { });
        var toggle = new AsyncRelayCommand(() => moreLayout.SetShowMoreTodayAsync(!moreLayout.Current.ShowMoreToday));
        IReadOnlyList<TaskMenuEntry> OptionsMenu() => PageOptionsMenus.Today(true, noop, false, noop, _ => { }, _ => { }, moreLayout.Current.ShowMoreToday, toggle);
        TaskMenuEntry? moreEntry = OptionsMenu().FirstOrDefault(entry => entry.Header == "Show More today");
        Check("td1/more-today: Today's Options lists 'Show More today' in the Cards group (unchecked by default)",
            moreEntry is { IsChecked: false } && string.Join("|", OptionsMenu().Select(entry => entry.Header)).StartsWith("Cards|Arrange cards…|Show finished today|Show More today|", StringComparison.Ordinal));
        OptionsMenu().First(entry => entry.Header == "Show More today").Command!.Execute(null);
        await Task.Delay(50);
        Check("td1/more-today: choosing it from Options turns it on and the menu then shows it checked", moreLayout.Current.ShowMoreToday && OptionsMenu().First(entry => entry.Header == "Show More today").IsChecked);
        var moreReload = new TodayLayoutService(host.Docs, () => false);
        moreReload.LoadBlocking();
        Check("td1/more-today: the choice is stored in 'today.layout' and reloaded", moreReload.Current.ShowMoreToday);
        var morePage = new TodaySettingsViewModel(moreLayout);
        Check("td1/more-today: Settings > Today shows the same choice", morePage.ShowMoreToday);
        morePage.ShowMoreToday = false;
        await Task.Delay(50);
        Check("td1/more-today: turning it off in Settings is the same stored choice (Options reads it off)",
            !moreLayout.Current.ShowMoreToday && !OptionsMenu().First(entry => entry.Header == "Show More today").IsChecked);
        Check("td1/more-today: hidden is gone (a count inside no longer brings it back); only a profile's unlock offer does; shown always shows",
            !TodayLayoutRules.ShowsMoreToday(false, false) && TodayLayoutRules.ShowsMoreToday(false, true) && TodayLayoutRules.ShowsMoreToday(true, false)
            && !Read("ViewModels/MoreTodayViewModel.cs").Contains("|| HasAlert ||", StringComparison.Ordinal));
        Check("td1/more-today: hiding it only changes the fold's own visibility (nothing else on the page is bound to it)",
            todayXaml.Split("MoreToday.ShowsCard").Length == 2);
        var legacy = PageOptionsMenus.Today(true, noop, false, noop, _ => { }, _ => { });
        Check("td1/more-today: the menu without the page's switch keeps its old rows", legacy.All(entry => entry.Header != "Show More today"));

        // ------------------------------------------------------------------ 4. Daily steps left Today
        Check("td1/steps: TodayPart has no DailySteps and no part is keyed 'daily-steps'",
            !Enum.GetNames<TodayPart>().Contains("DailySteps") && TodayParts.All.All(info => info.Key != "daily-steps") && TodayParts.All.Count == 7);
        string sidebarCode = Read("ViewModels/TodaySidebarViewModel.cs") + Read("ViewModels/TodaySidebarPartViewModel.cs") + Read("Views/TodaySidebarView.axaml");
        Check("td1/steps: the sidebar has no steps card any more", !sidebarCode.Contains("Steps", StringComparison.Ordinal) && !sidebarCode.Contains("DailySteps", StringComparison.Ordinal));
        Check("td1/steps: SyncSteps, the daily steps service and the Stats steps reader are kept for goals",
            File.Exists(App + "Services/DailyStepsService.cs") && File.Exists(App + "Services/Sync/PhoneSteps.cs")
            && Read("App.axaml.cs").Contains("GoalSourceDataService", StringComparison.Ordinal) && Read("Services/Goals/GoalSourceDataService.cs").Contains("Func<SyncSteps?>? Steps", StringComparison.Ordinal));

        var oldDoc = JsonDocument.Parse("""
            {"outsideSession":[{"key":"next-up","placement":0},{"key":"daily-steps","placement":1},{"key":"lunch-chip","placement":1}],
             "inSession":[{"key":"daily-steps","placement":2},{"key":"goals","placement":0}],"sidebarInSession":1,"showFinishedToday":false}
            """).RootElement;
        var oldDevice = new GoalSyncDevice("td1old", Guid.Parse("a2000000-0000-0000-0000-00000000000a"), clk, key);
        await oldDevice.Docs.SaveAsync(TodayLayoutService.DocumentKey, oldDoc);
        var oldLayout = new TodayLayoutService(oldDevice.Docs, () => false);
        oldLayout.LoadBlocking();
        Check("td1/steps: a saved layout that still names daily-steps reads without a crash, the key dropped, the rest kept",
            oldLayout.Parts(false).All(choice => choice.Key != "daily-steps") && oldLayout.Parts(true).All(choice => choice.Key != "daily-steps")
            && oldLayout.Parts(false).Count == TodayParts.All.Count && oldLayout.Parts(true).Count == TodayParts.All.Count
            && oldLayout.Parts(false)[0].Key == "next-up" && oldLayout.Parts(true)[0].Key == "goals" && !oldLayout.Current.ShowFinishedToday
            && oldLayout.Current.SidebarInSession == TodaySidebarInSession.Quiet);
        Check("td1/steps: and steps counted as on Today there (a chip in one layout) -> the one-time card is to show", oldLayout.Current.StepsMovedNote == StepsMovedNote.Show);
        var oldAgain = new TodayLayoutService(oldDevice.Docs, () => false);
        oldAgain.LoadBlocking();
        Check("td1/steps: the decision is stored and a second read doesn't decide again (the old key is gone from the document)",
            oldAgain.Current.StepsMovedNote == StepsMovedNote.Show);

        var offDevice = new GoalSyncDevice("td1off", Guid.Parse("a3000000-0000-0000-0000-00000000000a"), clk, key);
        await offDevice.Docs.SaveAsync(TodayLayoutService.DocumentKey, JsonDocument.Parse(
            """{"outsideSession":[{"key":"daily-steps","placement":2}],"inSession":[{"key":"daily-steps","placement":2}]}""").RootElement);
        var offLayout = new TodayLayoutService(offDevice.Docs, () => false);
        offLayout.LoadBlocking();
        Check("td1/steps: steps turned Off in both layouts -> the card is Done (steps weren't on Today)", offLayout.Current.StepsMovedNote == StepsMovedNote.Done);
        var otherDevice = new GoalSyncDevice("td1oth", Guid.Parse("a4000000-0000-0000-0000-00000000000a"), clk, key);
        await otherDevice.Docs.SaveAsync(TodayLayoutService.DocumentKey, JsonDocument.Parse("""{"outsideSession":[{"key":"next-up","placement":0}]}""").RootElement);
        var otherLayout = new TodayLayoutService(otherDevice.Docs, () => false);
        otherLayout.LoadBlocking();
        Check("td1/steps: a layout from before steps existed (key absent: the default chip) counts as steps on Today", otherLayout.Current.StepsMovedNote == StepsMovedNote.Show);
        await otherLayout.ResetAsync();
        Check("td1/steps: Reset keeps the note as it is", otherLayout.Current.StepsMovedNote == StepsMovedNote.Show);
        await otherLayout.FinishStepsMovedNoteAsync();
        await otherLayout.ResetAsync();
        var otherAgain = new TodayLayoutService(otherDevice.Docs, () => false);
        otherAgain.LoadBlocking();
        Check("td1/steps: once finished it stays finished across Reset and a restart", otherLayout.Current.StepsMovedNote == StepsMovedNote.Done && otherAgain.Current.StepsMovedNote == StepsMovedNote.Done);

        // The one-time card.
        var cardDevice = new GoalSyncDevice("td1card", Guid.Parse("a5000000-0000-0000-0000-00000000000a"), clk, key);
        var cardLayout = new TodayLayoutService(cardDevice.Docs, () => false);
        cardLayout.LoadBlocking();
        var steps = new DailyStepsService(cardDevice.Docs, clk);
        steps.LoadBlocking();
        var card = new StepsMovedCardViewModel(cardLayout, steps, cardDevice.Goals);
        bool noneAtFirst = !card.IsVisible && !cardDevice.Store.Lists.LiveGoals.Any(StepsGoal);
        var phoneCard = new SyncDeviceCard(Guid.NewGuid(), "Phone", SyncDeviceCard.KindPhone, "0.1.133", clk.Now, [SyncDeviceCard.MethodDrive], false, new Dictionary<Guid, DateTimeOffset>());
        var phoneFile = new SyncFile(SyncFile.CurrentFormatVersion, phoneCard, [], [], null, [])
        {
            Steps = new SyncSteps(9000, clk.Now, [new SyncStepDay(DateOnly.FromDateTime(clk.Now.DateTime), 6240)]),
        };
        steps.Follow([new ReceivedDevice(phoneFile, clk.Now, "drive", [])]);
        Check("td1/steps-card: it shows when steps were on Today, a phone shares steps and there is no steps goal (nothing created yet)",
            noneAtFirst && card.IsVisible && !cardDevice.Store.Lists.LiveGoals.Any(StepsGoal));
        steps.Follow([]);
        Check("td1/steps-card: no phone sharing steps -> no card", !card.IsVisible);
        steps.Follow([new ReceivedDevice(phoneFile, clk.Now, "drive", [])]);
        await steps.SetHiddenAsync(true);
        Check("td1/steps-card: the old steps card was hidden on this PC -> no card (steps weren't shown)", !card.IsVisible);
        await steps.SetHiddenAsync(false);
        Check("td1/steps-card: back to visible", card.IsVisible);

        var addCommand = (IAsyncRelayCommand)card.AddGoalCommand;
        await addCommand.ExecuteAsync(null);
        G.Goal? made = cardDevice.Store.Lists.LiveGoals.FirstOrDefault(StepsGoal);
        Check("td1/steps-card: one tap makes a Steps goal, 8,000 a day, Show on Today on, counted from Health Connect steps",
            made is { ShowOnToday: true, Kind: G.GoalKind.Amount } && made.Target is { Period: G.GoalPeriod.Day, Amount: 8000, Unit: G.GoalUnit.Steps, Direction: G.GoalDirection.AtLeast }
            && made.Sources.Count == 1 && made.Sources[0].Type == G.GoalSourceType.HealthSteps && made.Name == "Steps" && made.AreaId == cardDevice.Store.Lists.LiveAreas.First().Id,
            made?.ToString() ?? "no goal");
        Check("td1/steps-card: after that the card is gone and finished for good", !card.IsVisible && cardLayout.Current.StepsMovedNote == StepsMovedNote.Done);
        await addCommand.ExecuteAsync(null);
        Check("td1/steps-card: a second tap makes no second goal", cardDevice.Store.Lists.LiveGoals.Count(StepsGoal) == 1);
        var cardAgain = new TodayLayoutService(cardDevice.Docs, () => false);
        cardAgain.LoadBlocking();
        Check("td1/steps-card: it never comes back after a restart, even if the goal is deleted later",
            cardAgain.Current.StepsMovedNote == StepsMovedNote.Done);

        // Dismiss.
        var dismissDevice = new GoalSyncDevice("td1dis", Guid.Parse("a6000000-0000-0000-0000-00000000000a"), clk, key);
        var dismissLayout = new TodayLayoutService(dismissDevice.Docs, () => false);
        dismissLayout.LoadBlocking();
        var dismissSteps = new DailyStepsService(dismissDevice.Docs, clk);
        dismissSteps.Follow([new ReceivedDevice(phoneFile, clk.Now, "drive", [])]);
        var dismissCard = new StepsMovedCardViewModel(dismissLayout, dismissSteps, dismissDevice.Goals);
        bool shownBefore = dismissCard.IsVisible;
        await ((IAsyncRelayCommand)dismissCard.DismissCommand).ExecuteAsync(null);
        var dismissAgain = new TodayLayoutService(dismissDevice.Docs, () => false);
        dismissAgain.LoadBlocking();
        var dismissCard2 = new StepsMovedCardViewModel(dismissAgain, dismissSteps, dismissDevice.Goals);
        Check("td1/steps-card: x hides it for good (also in a new run) and creates no goal",
            shownBefore && !dismissCard.IsVisible && !dismissCard2.IsVisible && !dismissDevice.Store.Lists.LiveGoals.Any(StepsGoal));

        // A steps goal made by hand already exists.
        var handDevice = new GoalSyncDevice("td1hand", Guid.Parse("a7000000-0000-0000-0000-00000000000a"), clk, key);
        var handLayout = new TodayLayoutService(handDevice.Docs, () => false);
        handLayout.LoadBlocking();
        var handSteps = new DailyStepsService(handDevice.Docs, clk);
        handSteps.Follow([new ReceivedDevice(phoneFile, clk.Now, "drive", [])]);
        await handDevice.Goals.AddGoalAsync(new G.Goal(Guid.NewGuid(), handDevice.Store.Lists.LiveAreas.First().Id, "Walk", "steps", "#0D9488", G.GoalKind.Amount,
            new G.GoalTarget(G.GoalPeriod.Day, 10000, G.GoalUnit.Steps), [new G.GoalSourceRule(Guid.NewGuid(), G.GoalSourceType.HealthSteps)], clk.Now, 5, clk.Now));
        var handCard = new StepsMovedCardViewModel(handLayout, handSteps, handDevice.Goals);
        Check("td1/steps-card: with a steps goal already there the card never shows (and is finished)",
            !handCard.IsVisible && handLayout.Current.StepsMovedNote == StepsMovedNote.Done && handDevice.Store.Lists.LiveGoals.Count(StepsGoal) == 1);
        Check("td1/steps-card: nothing in the app creates the goal by itself (only the card's and the assistant's button)",
            Read("ViewModels/StepsMovedCardViewModel.cs").Split("AddGoalAsync(").Length == 3 && !Read("App.axaml.cs").Contains("AddGoalCommand", StringComparison.Ordinal));

        // ------------------------------------------------------------------ 5. SetupFeatures entry and the assistant page
        string features = Read("Services/Setup/SetupFeatures.cs");
        Check("td1/setup: SetupFeatures has the Today entry for 0.1.134 with its assistant page, and the quick first-run flow leaves the page out",
            features.Contains("\"today.choices\", \"0.1.134\"", StringComparison.Ordinal) && features.Contains("AssistantStep.TodayChoices", StringComparison.Ordinal)
            && !AccountabiliBuddy.App.Services.Setup.AssistantFlow.Steps(true, true, true, false, false, hasTaskList: false, ringChoice: false).Contains(AccountabiliBuddy.App.ViewModels.AssistantStep.TodayChoices));
        Check("td1/setup: the assistant page exists in the window and in the view model's titles / Next / Finish",
            Read("Views/SetupAssistantWindow.axaml").Contains("IsVisible=\"{Binding IsTodayChoices}\"", StringComparison.Ordinal)
            && Read("ViewModels/SetupAssistantViewModel.cs").Contains("AssistantStep.TodayChoices => \"Today: hide what you don't use\"", StringComparison.Ordinal)
            && Read("ViewModels/SetupAssistantViewModel.cs").Contains("case AssistantStep.TodayChoices:", StringComparison.Ordinal));
        string hardRules = File.ReadAllText(RepoPaths.Root + "/doc/hard-rules.md");
        Check("td1/rules: doc/hard-rules.md has the TD1 Today rules (hide anything, More today, steps to Goals)",
            hardRules.Contains("Every part of Today can be hidden in either layout (TD1", StringComparison.Ordinal) && hardRules.Contains("Steps now live in Goals", StringComparison.Ordinal));

        foreach (GoalSyncDevice device in new[] { host, oldDevice, offDevice, otherDevice, cardDevice, dismissDevice, handDevice })
        {
            device.Dispose();
        }
    }

    private static bool StepsGoal(G.Goal goal) =>
        goal.Target.Unit == G.GoalUnit.Steps || goal.Sources.Any(rule => rule.Type == G.GoalSourceType.HealthSteps);
}
