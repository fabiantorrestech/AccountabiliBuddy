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

namespace AccountabiliBuddy.AppChecks.TodayPage;

/// <summary>Round 2 R2a: Today layout, sidebar state, the new menus, and the R2 review fixes.</summary>
internal static class TodayLayoutAndMenusChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var wait = w.Wait;
        var service = w.Service;
        var noopR2 = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
        string r2Dir = DataDirGuard.NewFolder("r2a");
        var r2Db = new LocalDatabase(r2Dir);
        var r2Store = new SqliteJsonDocumentStore(r2Db, clock);
        bool pb = false;
        var layoutA = new AccountabiliBuddy.App.Services.Today.TodayLayoutService(r2Store, () => pb);
        layoutA.LoadBlocking();
        string Places(IReadOnlyList<AccountabiliBuddy.App.Services.Today.TodayPartChoice> parts) => string.Join(",", parts.Select(part => $"{part.Key}:{part.Placement}"));
        string defaults = Places(layoutA.Parts(false));
        Check("r2a/layout: defaults follow the board (Next up, goals, come back to as panels; timers, lunch, Beeminder chips; calendar changes off; no steps part since TD1)",
            defaults == "next-up:Panel,goals:Panel,comebacks:Panel,timers:Chip,lunch-chip:Chip,beeminder:Chip,calendar-changes:Off", defaults);
        Check("r2a/layout: the session card and This session are not parts (they can never be turned off)",
            AccountabiliBuddy.App.Services.Today.TodayParts.All.All(part => part.Key is not ("session" or "start" or "this-session" or "session-card")));
        int changed = 0;
        layoutA.Changed += (_, _) => changed++;
        bool placed = await layoutA.SetPlacementAsync(false, "timers", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Panel);
        await layoutA.MoveAsync(false, "beeminder", 0);
        await layoutA.SetSidebarOutsideAsync(AccountabiliBuddy.App.Services.Today.TodaySidebarOutside.Rail);
        await layoutA.SetShowFinishedTodayAsync(false);
        var layoutB = new AccountabiliBuddy.App.Services.Today.TodayLayoutService(r2Store, () => pb);
        layoutB.LoadBlocking();
        Check("r2a/layout: a placement, an order, the side column and Finished today persist ('today.layout') and come back after a restart",
            placed && changed == 4 && layoutB.Parts(false)[0].Key == "beeminder"
            && layoutB.Parts(false).First(part => part.Key == "timers").Placement == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Panel
            && layoutB.Current.SidebarOutside == AccountabiliBuddy.App.Services.Today.TodaySidebarOutside.Rail && !layoutB.Current.ShowFinishedToday,
            Places(layoutB.Parts(false)));
        Check("r2a/layout: the in-session layout is its own (still the defaults)", Places(layoutB.Parts(true)) == defaults, Places(layoutB.Parts(true)));
        bool lunchOffAb = await layoutA.SetPlacementAsync(false, "lunch-chip", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off);
        Check("r2a/layout: outside ProductaBuddy the lunch chip can't be turned off (refused, unchanged)",
            !lunchOffAb && layoutA.Parts(false).First(part => part.Key == "lunch-chip").Placement == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip);
        pb = true;
        bool lunchOffPb = await layoutA.SetPlacementAsync(false, "lunch-chip", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off);
        var lunchChoice = layoutA.Parts(false).First(part => part.Key == "lunch-chip");
        bool offInPb = layoutA.EffectivePlacement(lunchChoice) == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off;
        pb = false;
        bool chipInAb = layoutA.EffectivePlacement(lunchChoice) == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip;
        Check("r2a/layout: in ProductaBuddy lunch can be off; back in AccountabiliBuddy a stored Off draws it as a chip",
            lunchOffPb && offInPb && chipInAb);
        Check("r2a/layout: Resolve drops unknown and repeated keys and adds missing parts in their default place",
            Places(AccountabiliBuddy.App.Services.Today.TodayLayoutRules.Resolve(
                [new("nonsense", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Panel), new("timers", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off),
                 new("timers", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Panel)]))
            == "timers:Off,next-up:Panel,goals:Panel,comebacks:Panel,lunch-chip:Chip,beeminder:Chip,calendar-changes:Off");
        var restoreJson = System.Text.Json.JsonDocument.Parse(
            """{"outsideSession":[{"key":"lunch-chip","placement":2},{"key":"old-part","placement":0}],"sidebarInSession":1,"showFinishedToday":true}""").RootElement;
        int beforeRestore = changed;
        string? restoreNote = await layoutA.RestoreAsync(restoreJson);
        Check("r2a/layout: a backup restores through the service (redraws, unknown parts dropped, lunch still a chip outside ProductaBuddy)",
            restoreNote is null && changed > beforeRestore && layoutA.Parts(false)[0].Key == "lunch-chip"
            && layoutA.EffectivePlacement(layoutA.Parts(false)[0]) == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip
            && layoutA.Parts(false).All(part => part.Key != "old-part")
            && layoutA.Current.SidebarInSession == AccountabiliBuddy.App.Services.Today.TodaySidebarInSession.Quiet,
            Places(layoutA.Parts(false)));
        Check("r2a/layout: 'today.layout' is a device setting (in backups, never synced)",
            AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.IsDevice("today.layout")
            && !AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.SyncedKeys.Contains("today.layout")
            && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.Unclassified(["today.layout"]).Count == 0);
        string appSource = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/App.axaml.cs");
        Check("r2a/layout: the app registers a backup restorer for 'today.layout' that goes through TodayLayoutService",
            appSource.Contains("DeviceRestorers[AccountabiliBuddy.App.Services.Today.TodayLayoutService.DocumentKey] = restoredTodayLayout.RestoreAsync", StringComparison.Ordinal));

        // The sidebar's open / hidden rules.
        var state = new AccountabiliBuddy.App.Services.Today.TodaySidebarState();
        bool startsOpen = state.IsOpen;
        state.Toggle();
        bool hiddenByUser = !state.IsOpen;
        state.SessionChanged(true);
        bool railInSession = !state.IsOpen;
        state.Toggle();
        bool openedInSession = state.IsOpen && !state.IsQuiet;
        state.SessionChanged(false);
        bool rememberedHidden = !state.IsOpen;
        state.Toggle();
        state.SessionChanged(true);
        state.SessionChanged(false);
        Check("r2a/sidebar: outside a session it remembers open / hidden (starts open); a session hides it to the rail; Ctrl+\\ in a session doesn't change the memory",
            startsOpen && hiddenByUser && railInSession && openedInSession && rememberedHidden && state.IsOpen);
        var quiet = new AccountabiliBuddy.App.Services.Today.TodaySidebarState(AccountabiliBuddy.App.Services.Today.TodaySidebarInSession.Quiet, AccountabiliBuddy.App.Services.Today.TodaySidebarOutside.Rail);
        bool railOutside = !quiet.IsOpen;
        quiet.SessionChanged(true);
        bool quietInSession = quiet.IsOpen && quiet.IsQuiet;
        quiet.Toggle();
        quiet.SessionChanged(false);
        bool railAgain = !quiet.IsOpen && !quiet.IsQuiet;
        quiet.SettingsChanged(AccountabiliBuddy.App.Services.Today.TodaySidebarInSession.Shown, AccountabiliBuddy.App.Services.Today.TodaySidebarOutside.Open);
        bool openNow = quiet.IsOpen;
        Check("r2a/sidebar: Rail / Open / Quiet / Shown choices (Quiet = open but faded in a session; a changed choice applies to the state the day is in)",
            railOutside && quietInSession && railAgain && openNow);

        // The title-bar Session menu: both ends go through the app's end flow (the delegates the app gives: SessionEndFlow).
        var r2Config = new ConfigurationService(new SqliteProfileStore(r2Db, clock), r2Store, clock);
        r2Config.LoadBlocking();
        var r2Sessions = new SessionController(new SessionEngine(clock), r2Config, clock);
        var r2StepAway = new StepAwayService(r2Sessions, new NoIdleDetector(), new NoCursorPosition(), new NoGlobalHotkey(), r2Store, clock);
        r2StepAway.LoadBlocking();
        int endCalls = 0, toQueuedCalls = 0;
        var control = new AccountabiliBuddy.App.ViewModels.SessionControlViewModel(
            r2Sessions, r2StepAway, new SessionLayoutService(r2Sessions, clock), () => { }, () => { endCalls++; return Task.CompletedTask; })
        {
            EndToQueued = () => { toQueuedCalls++; return Task.CompletedTask; },
            OffersEndToQueued = () => true,
        };
        bool noMenuIdle = control.MenuEntries().Count == 0;
        r2Sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        control.Refresh();
        var menu = control.MenuEntries();
        var endEntry = menu[^1];
        var toQueuedEntry = menu.FirstOrDefault(entry => entry.Header == "End and mark the rest unfinished");
        endEntry.Command?.Execute(null);
        toQueuedEntry?.Command?.Execute(null);
        Check("r2a/menus: the Session menu reads 'Session · ends 1:23 PM' first; Step away (with its timer note), Pause timer, Add 10 minutes; End session red and last",
            noMenuIdle && menu[0] is { IsHeading: true } heading && heading.Header.StartsWith("Session · ends ", StringComparison.Ordinal)
            && heading.Header.EndsWith("M", StringComparison.Ordinal)
            && menu.Any(entry => entry.Header == "Step away" && entry.Note is { Length: > 0 }) && menu.Any(entry => entry.Header == "Pause timer")
            && menu.Any(entry => entry.Header == "Add 10 minutes") && endEntry is { IsDanger: true, Header: "End session" }
            && menu.All(entry => entry.Value is null && entry.Shortcut is null),
            string.Join(" | ", menu.Select(entry => entry.Header)));
        Check("r2a/menus: End session and End and mark the rest unfinished run the app's end delegates (no new way to end)",
            endCalls == 1 && toQueuedCalls == 1 && r2Sessions.State.IsActive);
        Check("r2a/menus: the app gives the title bar SessionEndFlow for both ends (wait and reason), and the session card's End is the same flow",
            appSource.Contains("() => _endFlow!.TryEndSessionAsync(VisibleMainWindow()))", StringComparison.Ordinal)
            && appSource.Contains("_endFlow!.TryEndSessionAsync(VisibleMainWindow(), unfinishedToQueued: true)", StringComparison.Ordinal)
            && appSource.Contains("_dayBar, () => _endFlow.TryEndSessionAsync(VisibleMainWindow()))", StringComparison.Ordinal));
        int cardEnds = 0;
        var focus = new AccountabiliBuddy.App.ViewModels.FocusViewModel(r2Sessions, r2Config, r2StepAway, null, null, () => { cardEnds++; return Task.CompletedTask; });
        var cardMenu = focus.CardMenu();
        cardMenu[^1].Command?.Execute(null);
        Check("r2a/menus: the session card's ⋯ ends with End session (red), which runs the same end delegate",
            cardMenu[^1] is { IsDanger: true, Header: "End session" } && cardEnds == 1, string.Join(" | ", cardMenu.Select(entry => entry.Header)));
        r2Sessions.EndSession(earlyEndReason: null);

        // Today's Options (board Today-PC-Options).
        var openedSections = new List<AccountabiliBuddy.App.ViewModels.SettingsSection>();
        var openedAreas = new List<string>();
        var todayMenu = AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Today(false, noopR2, true, noopR2, openedSections.Add, openedAreas.Add);
        todayMenu.First(entry => entry.Header == "Arrange cards…").Command?.Execute(null);
        todayMenu.First(entry => entry.Header == "Sidebar items and order…").Command?.Execute(null);
        todayMenu[^1].Command?.Execute(null);
        Check("r2a/options: Cards › Arrange cards…, Show finished today; Today sidebar › Show the sidebar ✓, Sidebar items and order…; Today settings ›",
            string.Join("|", todayMenu.Where(entry => !entry.IsSeparator).Select(entry => entry.Header))
                == "Cards|Arrange cards…|Show finished today|Today sidebar|Show the sidebar|Sidebar items and order…|Today settings"
            && todayMenu.First(entry => entry.Header == "Show the sidebar").IsChecked && !todayMenu.First(entry => entry.Header == "Show finished today").IsChecked
            && todayMenu.All(entry => entry.Value is null));
        Check("r2a/options: Arrange cards… and Sidebar items and order… open Settings › Today at that part; the last row opens Settings › Today",
            openedAreas.SequenceEqual([AccountabiliBuddy.App.ViewModels.PageOptionsMenus.TodayCardsArea, AccountabiliBuddy.App.ViewModels.PageOptionsMenus.TodaySidebarArea])
            && openedSections.SequenceEqual([AccountabiliBuddy.App.ViewModels.SettingsSection.Today]));

        // Settings › Today.
        pb = false;
        await layoutA.ResetAsync();
        var page = new AccountabiliBuddy.App.ViewModels.TodaySettingsViewModel(layoutA);
        var lunchRow = page.Parts.First(row => row.Key == "lunch-chip");
        Check("r2a/settings: Settings › Today lists every part; outside ProductaBuddy the lunch row offers Panel / Chip only, the others Panel / Chip / Off",
            page.Parts.Count == AccountabiliBuddy.App.Services.Today.TodayParts.All.Count && lunchRow.PlaceNames.SequenceEqual(["Panel", "Chip"])
            && page.Parts.Where(row => row.Key != "lunch-chip").All(row => row.PlaceNames.SequenceEqual(["Panel", "Chip", "Off"])));
        page.Parts.First(row => row.Key == "calendar-changes").PlaceIndex = 1;
        await Task.Delay(50);
        await page.MoveByAsync("calendar-changes", -1);
        Check("r2a/settings: a row's Panel / Chip / Off and Alt+↑ save at once in the layout being edited",
            layoutA.Parts(false).First(part => part.Key == "calendar-changes").Placement == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip
            && layoutA.Parts(false).ToList().FindIndex(part => part.Key == "calendar-changes") == 5,
            Places(layoutA.Parts(false)));
        Check("r2a/settings: Settings › Today isn't a locked row (it only changes what Today draws) and Settings still opens on Your day",
            File.ReadAllText(Path.Combine(RepoPaths.Root + "/src/AccountabiliBuddy.App", "ViewModels", "SettingsViewModel.cs"))
                .Contains("SelectedRowIndex = IndexOf(SettingsSection.YourDay);", StringComparison.Ordinal));

        // ---- R2 review fixes ----
        // 2: a mode switch redraws the layout (the lunch rule follows the mode in force).
        pb = true;
        var modePage = new AccountabiliBuddy.App.ViewModels.TodaySettingsViewModel(layoutA);
        bool offOfferedInPb = modePage.Parts.First(row => row.Key == "lunch-chip").PlaceNames.Contains("Off");
        await layoutA.SetPlacementAsync(false, "lunch-chip", AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off);
        int modeChanges = 0;
        layoutA.Changed += (_, _) => modeChanges++;
        pb = false;
        layoutA.ModeChanged();
        var lunchRowAfter = modePage.Parts.First(row => row.Key == "lunch-chip");
        Check("r2fix/mode: a mode switch raises Changed; Settings › Today then drops Off for lunch and the stored Off draws as a chip",
            offOfferedInPb && modeChanges == 1 && lunchRowAfter.PlaceNames.SequenceEqual(["Panel", "Chip"]) && lunchRowAfter.Placement == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip
            && layoutA.EffectivePlacement(layoutA.Parts(false).First(part => part.Key == "lunch-chip")) == AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Chip);
        Check("r2fix/mode: the app calls ModeChanged on a guidance change and on the app name's change",
            appSource.Contains("_todayLayout?.ModeChanged()", StringComparison.Ordinal) && appSource.Contains("AppBrand.Changed += (_, _) => Dispatcher.UIThread.Post(todayLayout.ModeChanged);", StringComparison.Ordinal));

        // 3: a damaged "today.layout" never throws, at start or from a backup.
        string damagedDir = DataDirGuard.NewFolder("r2fix-damaged");
        var damagedDb = new LocalDatabase(damagedDir);
        var damagedStore = new SqliteJsonDocumentStore(damagedDb, clock);
        await damagedStore.SaveAsync("today.layout", System.Text.Json.JsonDocument.Parse("""{"outsideSession":[null,{"key":null,"placement":0},{"key":"timers","placement":0}],"inSession":[null]}""").RootElement);
        var damaged = new AccountabiliBuddy.App.Services.Today.TodayLayoutService(damagedStore, () => false);
        string damagedParts = "";
        bool damagedThrew = false;
        try
        {
            damaged.LoadBlocking();
            damagedParts = Places(damaged.Parts(false)) + " / " + Places(damaged.Parts(true));
        }
        catch (Exception ex)
        {
            damagedThrew = true;
            damagedParts = ex.GetType().Name;
        }

        Check("r2fix/damaged: a stored layout with null entries loads (nulls skipped, the rest kept) and never throws",
            !damagedThrew && damagedParts.StartsWith("timers:Panel,next-up:Panel", StringComparison.Ordinal) && damagedParts.Contains(" / next-up:Panel", StringComparison.Ordinal), damagedParts);
        Check("r2fix/damaged: Resolve skips null entries and null keys", Places(AccountabiliBuddy.App.Services.Today.TodayLayoutRules.Resolve([null!, new(null!, AccountabiliBuddy.App.Services.Today.TodayPartPlacement.Off)])) == defaults);
        string before = Places(damaged.Parts(false));
        var notes = new List<string?>();
        foreach (string bad in new[] { """{"outsideSession":[null]}""", """{"outsideSession":[{"key":null,"placement":1}]}""", """{"outsideSession":5}""", "[1,2]", "\"text\"", """{"sidebarInSession":9}""", """{"outsideSession":[{"key":"timers","placement":7}]}""" })
        {
            try
            {
                notes.Add(await damaged.RestoreAsync(System.Text.Json.JsonDocument.Parse(bad).RootElement));
            }
            catch (Exception ex)
            {
                notes.Add("THREW " + ex.GetType().Name);
            }
        }

        Check("r2fix/damaged: a backup's bad 'today.layout' (nulls, wrong types, values out of range) is refused with a note and changes nothing",
            notes.All(note => note is { } text && text.Contains("couldn't be read", StringComparison.Ordinal)) && Places(damaged.Parts(false)) == before,
            string.Join(" | ", notes));

        // 5: the lunch chip on the rail.
        Check("r2fix/rail: outside ProductaBuddy the lunch chip shows on the rail while the sidebar is hidden (when there is a lunch); not when open, in ProductaBuddy or with no lunch",
            AccountabiliBuddy.App.Services.Today.TodayLayoutRules.LunchOnRail(sidebarOpen: false, isProductaBuddy: false, lunchShown: true)
            && !AccountabiliBuddy.App.Services.Today.TodayLayoutRules.LunchOnRail(sidebarOpen: true, isProductaBuddy: false, lunchShown: true)
            && !AccountabiliBuddy.App.Services.Today.TodayLayoutRules.LunchOnRail(sidebarOpen: false, isProductaBuddy: true, lunchShown: true)
            && !AccountabiliBuddy.App.Services.Today.TodayLayoutRules.LunchOnRail(sidebarOpen: false, isProductaBuddy: false, lunchShown: false));
        string sidebarView = File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/Views/TodaySidebarView.axaml");
        Check("r2fix/rail: the rail draws the lunch chip from ShowsLunchOnRail; the hidden panel is disabled (out of the Tab order)",
            sidebarView.Contains("IsVisible=\"{Binding ShowsLunchOnRail}\"", StringComparison.Ordinal) && sidebarView.Contains("IsEnabled=\"{Binding IsOpen}\"", StringComparison.Ordinal));
    }
}
