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

namespace AccountabiliBuddy.AppChecks.Shell;

/// <summary>Title-bar fixes and back / forward like a browser (owner 2026-11-14): swipe, bubble, slide, chevrons, Ctrl+Alt+arrows.</summary>
internal static class TitleBarAndBackForwardChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var wait = w.Wait;
        var service = w.Service;
        string tbApp = RepoPaths.Root + "/src/AccountabiliBuddy.App";
        string TbRead(string relative) => File.ReadAllText(Path.Combine(tbApp, relative)).Replace("\r\n", "\n");
        var today = new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Today);
        var tasksPage = new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Tasks);
        var statsPage = new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Stats);
        var goalA = new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Goals, Goal: Guid.NewGuid());
        var goalB = goalA with { Goal = Guid.NewGuid() };
        var settingsSleep = new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Settings,
            Section: AccountabiliBuddy.App.ViewModels.SettingsSection.Sleep);

        // Push, back, forward, and the live state of the two buttons.
        var nav = new AccountabiliBuddy.App.Services.Navigation.NavigationHistory();
        int changes = 0;
        nav.Changed += (_, _) => changes++;
        bool emptyState = !nav.CanGoBack && !nav.CanGoForward && nav.Current is null;
        nav.Record(today);
        bool afterFirst = !nav.CanGoBack && !nav.CanGoForward && nav.Current == today;
        nav.Record(tasksPage);
        nav.Record(statsPage);
        bool atNewest = nav.CanGoBack && !nav.CanGoForward && nav.Current == statsPage && nav.Count == 3;
        Check("tbfix/history: nothing to go to at first; after pushes the back arrow is lit and forward greyed (the newest place); Changed raised each push",
            emptyState && afterFirst && atNewest && changes == 3, $"count {nav.Count}, changes {changes}");
        var back1 = nav.GoBack(_ => true);
        bool afterBack = back1 == tasksPage && nav.CanGoBack && nav.CanGoForward && nav.Current == tasksPage;
        var back2 = nav.GoBack(_ => true);
        bool atOldest = back2 == today && !nav.CanGoBack && nav.CanGoForward;
        var backNone = nav.GoBack(_ => true);
        Check("tbfix/history: Back goes one place at a time and lights forward; at the oldest back greys and another Back does nothing",
            afterBack && atOldest && backNone is null && nav.Current == today);
        var fwd1 = nav.GoForward(_ => true);
        var fwd2 = nav.GoForward(_ => true);
        var fwdNone = nav.GoForward(_ => true);
        Check("tbfix/history: Forward walks back to the newest place; there forward greys and another Forward does nothing",
            fwd1 == tasksPage && fwd2 == statsPage && fwdNone is null && nav.CanGoBack && !nav.CanGoForward);
        nav.GoBack(_ => true);
        nav.GoBack(_ => true);
        nav.Record(goalA);
        Check("tbfix/history: going somewhere new after Back clears the forward places (forward greys), like a browser",
            nav.Current == goalA && !nav.CanGoForward && nav.CanGoBack && nav.Count == 2 && nav.GoBack(_ => true) == today);

        // Same place twice, and a page that only gains its first section / goal / task.
        var refine = new AccountabiliBuddy.App.Services.Navigation.NavigationHistory();
        refine.Record(today);
        refine.Record(today);
        refine.Record(new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Goals));
        refine.Record(goalA);
        refine.Record(goalB);
        Check("tbfix/history: the same place twice is one entry; a page that then shows its first goal replaces its own entry; another goal is a new one",
            refine.Count == 3 && refine.GoBack(_ => true) == goalA && refine.GoBack(_ => true) == today);

        // Places that are gone are skipped (and dropped), both ways.
        var gone = new AccountabiliBuddy.App.Services.Navigation.NavigationHistory();
        gone.Record(today);
        gone.Record(goalA);
        gone.Record(settingsSleep);
        gone.Record(goalB);
        Guid deleted = goalA.Goal!.Value;
        Guid deletedLater = goalB.Goal!.Value;
        var skipBack = gone.GoBack(place => place.Goal != deleted);
        var skipBack2 = gone.GoBack(place => place.Goal != deleted);
        int afterDrop = gone.Count;
        var skipFwd = gone.GoForward(place => place.Goal != deleted && place.Goal != deletedLater);
        bool noFurther = gone.GoForward(place => place.Goal != deleted && place.Goal != deletedLater) is null;
        bool allGone = gone.GoBack(_ => false) is null;
        Check("tbfix/history: a deleted goal's place is skipped going back and forward (and dropped); with nothing left to reach, nothing moves",
            skipBack == settingsSleep && skipBack2 == today && afterDrop == 3 && skipFwd == settingsSleep && noFurther && !gone.CanGoForward && allGone && gone.Current == settingsSleep,
            $"{skipBack} / {skipBack2} / count {afterDrop} / {skipFwd} / {gone.Current}");

        // Cap.
        var capped = new AccountabiliBuddy.App.Services.Navigation.NavigationHistory();
        for (int i = 0; i < 60; i++)
        {
            capped.Record(new AccountabiliBuddy.App.Services.Navigation.NavigationPlace(AccountabiliBuddy.App.ViewModels.MainTab.Goals, Goal: new Guid(i + 1, 0, 0, new byte[8])));
        }

        int steps = 0;
        while (capped.GoBack(_ => true) is not null)
        {
            steps++;
        }

        Check("tbfix/history: at most 50 places are kept; the oldest go first",
            AccountabiliBuddy.App.Services.Navigation.NavigationHistory.Capacity == 50 && capped.Count == 50 && steps == 49
            && capped.Current?.Goal == new Guid(11, 0, 0, new byte[8]), $"count {capped.Count}, steps {steps}, oldest {capped.Current?.Goal}");

        // Keys: Alt+Left / Alt+Right only when nothing that has the keyboard uses them.
        var K = AccountabiliBuddy.App.Services.Navigation.NavigationKeys.FromKey;
        var Other = AccountabiliBuddy.App.Services.Navigation.NavigationFocus.Other;
        var Text = AccountabiliBuddy.App.Services.Navigation.NavigationFocus.TextInput;
        var Back = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Back;
        var Fwd = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Forward;
        Check("tbfix/keys: Alt+Left = Back, Alt+Right = Forward with nothing that uses them focused",
            K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt, false, Other) == Back
            && K(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt, false, Other) == Fwd);
        Check("tbfix/keys: Alt+Left / Alt+Right are not taken from a text box, nor when already handled (NAV2: a Tasks column header no longer keeps them)",
            K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt, false, Text) is null
            && K(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt, false, Text) is null
            && K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt, true, Other) is null
            && !Enum.GetNames<AccountabiliBuddy.App.Services.Navigation.NavigationFocus>().Contains("ColumnHeader"));
        Check("tbfix/keys: plain arrows, Ctrl or Shift+Alt arrows and Alt+Up/Down are never back / forward",
            K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.None, false, Other) is null
            && K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Control, false, Other) is null
            && K(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Shift, false, Other) is null
            && K(Avalonia.Input.Key.Up, Avalonia.Input.KeyModifiers.Alt, false, Other) is null
            && K(Avalonia.Input.Key.Down, Avalonia.Input.KeyModifiers.Alt, false, Other) is null);
        var P = AccountabiliBuddy.App.Services.Navigation.NavigationKeys.FromPointer;
        Check("tbfix/mouse: XButton1 = Back, XButton2 = Forward; other buttons are not navigation",
            P(Avalonia.Input.PointerUpdateKind.XButton1Pressed) == Back && P(Avalonia.Input.PointerUpdateKind.XButton2Pressed) == Fwd
            && P(Avalonia.Input.PointerUpdateKind.LeftButtonPressed) is null && P(Avalonia.Input.PointerUpdateKind.XButton1Released) is null
            && P(Avalonia.Input.PointerUpdateKind.RightButtonPressed) is null && P(Avalonia.Input.PointerUpdateKind.MiddleButtonPressed) is null);

        string windowCode = TbRead("MainWindow.axaml.cs");
        Check("tbfix/mouse: the main window routes its back / forward buttons (tunnel, handled too) to the view model's Go",
            windowCode.Contains("AddHandler(PointerPressedEvent, OnNavigationPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);", StringComparison.Ordinal)
            && windowCode.Contains("NavigationKeys.FromPointer(e.GetCurrentPoint(this).Properties.PointerUpdateKind) is HistoryDirection direction", StringComparison.Ordinal)
            && windowCode.Contains("viewModel.Go(direction);", StringComparison.Ordinal));
        Check("tbfix/keys: the window asks whether a text box has the keyboard before Alt+Left / Alt+Right go back / forward, ahead of the Tasks shortcuts",
            windowCode.Contains("focused is TextBox || focused.FindAncestorOfType<TextBox>() is not null", StringComparison.Ordinal)
            && !windowCode.Contains("TaskColumnView.IsHeader", StringComparison.Ordinal)
            && windowCode.IndexOf("NavigationKeys.FromKey(e.Key, e.KeyModifiers, e.Handled, FocusForNavigation())", StringComparison.Ordinal)
               < windowCode.IndexOf("_taskShortcuts.Handle(e, viewModel", StringComparison.Ordinal));
        string columnCode = TbRead("Views/TaskColumnView.axaml.cs");
        Check("tbfix/keys: a Tasks column header moves its column with Ctrl+Alt+Left / Ctrl+Alt+Right (and marks the key handled); NAV2",
            columnCode.Contains("e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) || e.Key is not (Key.Left or Key.Right)", StringComparison.Ordinal)
            && !columnCode.Contains("IsHeader(", StringComparison.Ordinal)
            && TbRead("Views/TaskColumnView.axaml").Contains("x:Name=\"HeaderButton\"", StringComparison.Ordinal));
        string navVm = TbRead("ViewModels/MainWindowViewModel.Navigation.cs");
        Check("tbfix/rules: no move while a modal dialog (or the unsaved-settings prompt) is open; tab changes are recorded only once the window shows them",
            navVm.Contains("if (IsModalOpen?.Invoke() == true || ShowsLeavePrompt)", StringComparison.Ordinal)
            && windowCode.Contains("viewModel.IsModalOpen = () => OwnedWindows.Any(window => window.IsVisible);", StringComparison.Ordinal)
            && windowCode.IndexOf("_shownTab = selected;", StringComparison.Ordinal) < windowCode.IndexOf("viewModel.RecordPlace();", StringComparison.Ordinal));
        Check("tbfix/rules: going back / forward only selects the tab, Settings row, task or goal (no lock is touched)",
            navVm.Contains("SelectedTab = (int)place.Tab;", StringComparison.Ordinal) && navVm.Contains("Settings.Select(section);", StringComparison.Ordinal)
            && navVm.Contains("Tasks.OpenTask(task);", StringComparison.Ordinal) && navVm.Contains("Goals.Select(goal);", StringComparison.Ordinal)
            && !navVm.Contains("IsLocked =", StringComparison.Ordinal) && !navVm.Contains("Unlock", StringComparison.Ordinal));

        // The buttons in the title bar.
        string windowXaml = TbRead("MainWindow.axaml");
        int startGroup = windowXaml.IndexOf("x:Name=\"TitleBarStart\"", StringComparison.Ordinal);
        int navButtons = windowXaml.IndexOf("x:Name=\"NavButtons\"", StringComparison.Ordinal);
        // The app name is the BrandName text (always "AccountabiliBuddy" since 81bb1e5e; the AB / PB badge after it says the mode).
        int brandName = windowXaml.IndexOf("x:Name=\"BrandName\"", StringComparison.Ordinal);
        bool brandIsProductName = brandName > 0
            && windowXaml.IndexOf("Text=\"{x:Static services:AppBrand.ProductName}\"", brandName, StringComparison.Ordinal) is int productAt
            && productAt > brandName && productAt < windowXaml.IndexOf("/>", brandName, StringComparison.Ordinal);
        string navBlock = navButtons > 0 && brandName > navButtons ? windowXaml[navButtons..brandName] : string.Empty;
        int navEnd = navButtons > 0 ? windowXaml.IndexOf("</StackPanel>", navButtons, StringComparison.Ordinal) : -1;
        string navButtonsOnly = navEnd > navButtons ? windowXaml[navButtons..navEnd] : string.Empty;
        Check("tbfix/buttons: back / forward are the first thing in the title bar's left group, before the app name, then one 1 px line (none to their left)",
            startGroup > 0 && navButtons > startGroup && brandName > navButtons && brandIsProductName
            && windowXaml[startGroup..navButtons].IndexOf("titleDivider", StringComparison.Ordinal) < 0
            && System.Text.RegularExpressions.Regex.Matches(navBlock, "Classes=\"titleDivider\"").Count == 1);
        Check("tbfix/buttons: tooltips Back · Alt+Left arrow / Forward, accessible names, Material ChevronLeft / ChevronRight (NAV2), bound to the commands (greyed when there's nowhere to go), never giving way",
            navBlock.Contains("ToolTip.Tip=\"Back \u00b7 Alt+\u2190\" AutomationProperties.Name=\"Back\"", StringComparison.Ordinal)
            && navBlock.Contains("ToolTip.Tip=\"Forward \u00b7 Alt+\u2192\" AutomationProperties.Name=\"Forward\"", StringComparison.Ordinal)
            && navBlock.Contains("Kind=\"ChevronLeft\"", StringComparison.Ordinal) && navBlock.Contains("Kind=\"ChevronRight\"", StringComparison.Ordinal)
            && navBlock.Contains("Command=\"{Binding GoBackCommand}\"", StringComparison.Ordinal) && navBlock.Contains("Command=\"{Binding GoForwardCommand}\"", StringComparison.Ordinal)
            && !navButtonsOnly.Contains("GiveWayPanel.Order", StringComparison.Ordinal) && !navButtonsOnly.Contains("Focusable=\"False\"", StringComparison.Ordinal)
            && navVm.Contains("[RelayCommand(CanExecute = nameof(CanGoBack))]", StringComparison.Ordinal)
            && navVm.Contains("[RelayCommand(CanExecute = nameof(CanGoForward))]", StringComparison.Ordinal));
        int navStyle = windowXaml.IndexOf("<Style Selector=\"Button.titleNav\">", StringComparison.Ordinal);
        int captionStyle = windowXaml.IndexOf("<!-- The window's own caption buttons", StringComparison.Ordinal);
        string navStyles = navStyle > 0 && captionStyle > navStyle ? windowXaml[navStyle..captionStyle] : string.Empty;
        Check("tbfix/buttons: enabled arrows are Ab.Ink, greyed ones Ab.Faint, from theme tokens only (no raw colour)",
            navStyles.Contains("Button.titleNav /template/ ContentPresenter#PART_ContentPresenter", StringComparison.Ordinal)
            && navStyles.Contains("Value=\"{DynamicResource Ab.Ink}\"", StringComparison.Ordinal)
            && navStyles.Contains("Button.titleNav:disabled /template/ ContentPresenter#PART_ContentPresenter\">\n            <Setter Property=\"Background\" Value=\"Transparent\" />\n            <Setter Property=\"Foreground\" Value=\"{DynamicResource Ab.Faint}\" />", StringComparison.Ordinal)
            && !System.Text.RegularExpressions.Regex.IsMatch(navStyles, "#[0-9A-Fa-f]{6}"));

        // ---- NAV2: Back / Forward like a browser (owner 2026-11-14): swipe, bubble, slide, chevrons, Ctrl+Alt+arrows ----
        {
            var SP = AccountabiliBuddy.App.Services.Navigation.SwipePhase.Tracking;
            var HD = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Back;
            const double notch = AccountabiliBuddy.App.Services.Navigation.SwipeTracker.NotchDelta;
            double threshold = AccountabiliBuddy.App.Services.Navigation.SwipeTracker.ThresholdNotches * notch;
            TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);
            var rightMeans = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Back;
            var otherWay = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Forward;
            double rightSign = AccountabiliBuddy.App.Services.Navigation.SwipeTracker.PositiveDeltaXIsSwipeRight ? 1 : -1;

            // SwipeTracker: threshold, progress, direction map.
            var t1 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            var a1 = t1.Feed(rightSign * threshold / 4, 0, Ms(0));
            var a2 = t1.Feed(rightSign * threshold / 4, 0, Ms(16));
            var a3 = t1.Feed(rightSign * threshold / 4, 0, Ms(32));
            var a4 = t1.Feed(rightSign * threshold / 4, 0, Ms(48));
            Check("nav2/swipe: progress follows the summed horizontal motion (0.25, 0.5, 0.75) and the swipe commits at the threshold",
                a1.Phase == SP && Math.Abs(a1.Progress - 0.25) < 1e-9 && Math.Abs(a2.Progress - 0.5) < 1e-9 && Math.Abs(a3.Progress - 0.75) < 1e-9
                && a4.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Commit && a4.Progress == 1,
                $"{a1} {a2} {a3} {a4}");
            Check("nav2/swipe: the threshold is about 3 wheel notches and (Default) the right swipe means Back",
                Math.Abs(AccountabiliBuddy.App.Services.Navigation.SwipeTracker.ThresholdNotches - 3.0) < 0.5 && rightMeans == HD && a4.Direction == rightMeans);
            var t2 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            var left = t2.Feed(-rightSign * threshold * 2, 0, Ms(0));
            Check("nav2/swipe: the other way is the other direction (Default style: right = Back, left = Forward)",
                left.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Commit && left.Direction == otherWay
                && AccountabiliBuddy.App.Services.Navigation.SwipeTracker.DirectionOf(rightSign, SwipeStyle.Default) == rightMeans
                && AccountabiliBuddy.App.Services.Navigation.SwipeTracker.DirectionOf(-rightSign, SwipeStyle.Default) == otherWay);
            // The Settings choice: Natural is the opposite, through the tracker too (Commit direction and the in-progress direction).
            var tn = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker { Style = SwipeStyle.Natural };
            var nProgress = tn.Feed(rightSign * threshold / 2, 0, Ms(0));
            var nCommit = tn.Feed(rightSign * threshold, 0, Ms(10));
            var td = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker { Style = SwipeStyle.Default };
            var dProgress = td.Feed(rightSign * threshold / 2, 0, Ms(0));
            var dCommit = td.Feed(rightSign * threshold, 0, Ms(10));
            Check("nav2/swipe-style: Default = swipe right goes Back, left Forward; Natural = the opposite (progress and commit), and a style change applies to the next event",
                dProgress.Direction == rightMeans && dCommit.Direction == rightMeans && nProgress.Direction == otherWay && nCommit.Direction == otherWay
                && AccountabiliBuddy.App.Services.Navigation.SwipeTracker.DirectionOf(rightSign, SwipeStyle.Natural) == otherWay
                && AccountabiliBuddy.App.Services.Navigation.SwipeTracker.DirectionOf(-rightSign, SwipeStyle.Natural) == rightMeans
                && new AccountabiliBuddy.App.Services.Navigation.SwipeTracker().Style == SwipeStyle.Default
                && !File.ReadAllText(RepoPaths.Root + "/src/AccountabiliBuddy.App/Services/Navigation/SwipeTracker.cs").Contains("SwipeRightMeans", StringComparison.Ordinal),
                $"{dProgress} {dCommit} {nProgress} {nCommit}");

            // Mostly vertical motion is a scroll, not a swipe.
            var t3 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            var vertical = Enumerable.Range(0, 40).Select(i => t3.Feed(rightSign * 0.3, 1.0, Ms(i * 10))).ToList();
            var ver2 = t3.Feed(0, 5, Ms(500));
            Check("nav2/swipe: an angled swipe that is mostly vertical is ignored (nothing builds, nothing commits)",
                vertical.All(state => state.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Idle) && ver2.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Idle);
            var t3b = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            t3b.Feed(rightSign * threshold / 2, 0, Ms(0));
            var mixed = t3b.Feed(rightSign * 0.1, 3, Ms(10));
            Check("nav2/swipe: a vertical event inside a swipe adds nothing to it", mixed.Phase == SP && Math.Abs(mixed.Progress - 0.5) < 1e-9, mixed.ToString());

            // The 250 ms pause ends the swipe and resets it.
            var t4 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            t4.Feed(rightSign * threshold * 0.6, 0, Ms(0));
            var justBefore = t4.Tick(Ms(240));
            var cancelled = t4.Tick(Ms(260));
            var restart = t4.Feed(rightSign * threshold * 0.2, 0, Ms(400));
            Check("nav2/swipe: a 250 ms pause cancels the swipe (bubble away) and the next one starts from zero",
                justBefore.Phase == SP && cancelled.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Cancelled
                && restart.Phase == SP && Math.Abs(restart.Progress - 0.2) < 1e-9
                && AccountabiliBuddy.App.Services.Navigation.SwipeTracker.IdleReset == Ms(250), $"{justBefore} {cancelled} {restart}");
            var t4b = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            t4b.Feed(rightSign * threshold * 0.6, 0, Ms(0));
            var gap = t4b.Feed(rightSign * threshold * 0.6, 0, Ms(300));
            Check("nav2/swipe: events further apart than the pause don't add up", gap.Phase == SP && Math.Abs(gap.Progress - 0.6) < 1e-9, gap.ToString());

            // One navigation per swipe.
            var t5 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            int commits = 0;
            for (int i = 0; i < 60; i++)
            {
                if (t5.Feed(rightSign * 0.4, 0, Ms(i * 16)).Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Commit)
                {
                    commits++;
                }
            }

            var afterTail = t5.Tick(Ms(60 * 16 + 300));
            int second = 0;
            for (int i = 0; i < 20; i++)
            {
                if (t5.Feed(rightSign * 0.4, 0, Ms(2000 + i * 16)).Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Commit)
                {
                    second++;
                }
            }

            Check("nav2/swipe: one navigation per swipe (the rest of it and its inertia are ignored); a new swipe after a pause navigates again",
                commits == 1 && afterTail.Phase == AccountabiliBuddy.App.Services.Navigation.SwipePhase.Idle && second == 1, $"{commits} {second}");
            var t6 = new AccountabiliBuddy.App.Services.Navigation.SwipeTracker();
            t6.Feed(rightSign * threshold * 0.5, 0, Ms(0));
            var back = t6.Feed(-rightSign * threshold * 0.3, 0, Ms(10));
            Check("nav2/swipe: reversing mid-swipe takes progress back", back.Phase == SP && Math.Abs(back.Progress - 0.2) < 1e-9 && back.Direction == rightMeans, back.ToString());

            // HorizontalScrollGuard: the walk over real ScrollViewers is checked in the render harness (needs the app's theme: nav2/guard-tree);
            // here the pure rule and the wiring.
            var Auto = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
            var Off = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            string guardCode = TbRead("Services/Navigation/HorizontalScrollGuard.cs");
            Check("nav2/guard: walks up from the source over every ancestor ScrollViewer (any one that can scroll sideways turns the swipe off); no source = not in a scroller",
                guardCode.Contains("source.GetSelfAndVisualAncestors()", StringComparison.Ordinal) && guardCode.Contains("visual is ScrollViewer scroller && CanScrollSideways(", StringComparison.Ordinal)
                && AccountabiliBuddy.App.Services.Navigation.HorizontalScrollGuard.IsInHorizontalScroller(null)
                == false);
            Check("nav2/guard: the pure rule (visibility, extent, viewport) and a half-pixel rounding slack",
                AccountabiliBuddy.App.Services.Navigation.HorizontalScrollGuard.CanScrollSideways(Auto, new Avalonia.Size(300, 10), new Avalonia.Size(200, 10))
                && !AccountabiliBuddy.App.Services.Navigation.HorizontalScrollGuard.CanScrollSideways(Off, new Avalonia.Size(300, 10), new Avalonia.Size(200, 10))
                && !AccountabiliBuddy.App.Services.Navigation.HorizontalScrollGuard.CanScrollSideways(Auto, new Avalonia.Size(200.3, 10), new Avalonia.Size(200, 10)));

            // Keys: Ctrl+Alt+arrows are not back / forward; Alt+arrows are, even on a Tasks column header (Other).
            Check("nav2/keys: Alt+Left / Alt+Right navigate when no text box has the keyboard (a focused column header is one such case); Ctrl+Alt+arrows never navigate",
                K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt, false, Other) == Back && K(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt, false, Other) == Fwd
                && K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Control, false, Other) is null
                && K(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Control, false, Other) is null
                && K(Avalonia.Input.Key.Left, Avalonia.Input.KeyModifiers.Alt, false, Text) is null);
            // Tasks redesign 4c (46481841): the header's tooltip is the view model's HeaderTip (a bin's and a label column's header alike).
            string columnXaml = TbRead("Views/TaskColumnView.axaml");
            string sectionVm = TbRead("ViewModels/TaskSectionViewModel.cs");
            int headerTipAt = sectionVm.IndexOf("public string HeaderTip => IsLabelColumn", StringComparison.Ordinal);
            int headerTipEnd = headerTipAt > 0 ? sectionVm.IndexOf(";\n", headerTipAt, StringComparison.Ordinal) : -1;
            string headerTip = headerTipAt > 0 && headerTipEnd > headerTipAt ? sectionVm[headerTipAt..headerTipEnd] : string.Empty;
            Check("nav2/keys: the column header moves with Ctrl+Alt+Left / Right (step -1 / +1), its tooltips and the grip's say so, and the old Alt-only text is gone",
                columnCode.Contains("_ = MoveAndKeepFocusAsync(column, e.Key == Key.Left ? -1 : 1);", StringComparison.Ordinal)
                && columnXaml.Contains("<Button x:Name=\"HeaderButton\"", StringComparison.Ordinal) && columnXaml.Contains("<Button x:Name=\"LabelHeaderButton\"", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.Matches(columnXaml, "KeyDown=\"OnHeaderKeyDown\"").Count == 2
                && System.Text.RegularExpressions.Regex.Matches(columnXaml, "ToolTip.Tip=\"\\{Binding HeaderTip\\}\"").Count == 2
                && System.Text.RegularExpressions.Regex.Matches(headerTip, "Ctrl\\+Alt\\+\u2190 / Ctrl\\+Alt\\+\u2192 moves the column").Count == 2
                && columnXaml.Contains("(Ctrl+Alt+\u2190 / Ctrl+Alt+\u2192 on its header)", StringComparison.Ordinal)
                && !System.Text.RegularExpressions.Regex.IsMatch(columnXaml, "(?<!Ctrl\\+)Alt\\+\u2190")
                && !System.Text.RegularExpressions.Regex.IsMatch(sectionVm, "(?<!Ctrl\\+)Alt\\+\u2190"),
                headerTip);
            string settingsVm = TbRead("ViewModels/TaskSettingsViewModel.cs");
            Check("nav2/keys: Settings' keyboard map lists Alt+Left/Right as Back / forward and Ctrl+Alt+Left/Right as the column move",
                settingsVm.Contains("new(\"Ctrl+Alt+\u2190 / Ctrl+Alt+\u2192\", \"Move a Shelf column left or right (on its header)\")", StringComparison.Ordinal)
                && settingsVm.Contains("new(\"Alt+\u2190 / Alt+\u2192\", \"Back / forward (anywhere but a text box)\")", StringComparison.Ordinal));

            // Chevrons, tooltips, the same 28 px slot.
            Check("nav2/buttons: ChevronLeft / ChevronRight at the same size in the same 28 x 32 slot, tooltips show the keys",
                navBlock.Contains("<mi:MaterialIcon Kind=\"ChevronLeft\" Width=\"18\" Height=\"18\" />", StringComparison.Ordinal)
                && navBlock.Contains("<mi:MaterialIcon Kind=\"ChevronRight\" Width=\"18\" Height=\"18\" />", StringComparison.Ordinal)
                && navBlock.Contains("Back \u00b7 Alt+\u2190", StringComparison.Ordinal) && navBlock.Contains("Forward \u00b7 Alt+\u2192", StringComparison.Ordinal)
                && navStyles.Contains("<Setter Property=\"Width\" Value=\"28\" />", StringComparison.Ordinal) && navStyles.Contains("<Setter Property=\"Height\" Value=\"32\" />", StringComparison.Ordinal));

            // The page slide: numbers, Animations Off, wiring.
            var Fwd2 = AccountabiliBuddy.App.Services.Navigation.HistoryDirection.Forward;
            var slideOut = AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.Out(Fwd2, 1);
            var planIn = AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.In(Fwd2, 0);
            Check("nav2/slide: forward = the old page fades out to the left (0 to -48 px) and the new one fades in from the right (+48 px to 0); back is the mirror",
                AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.OutTarget(Fwd2) == -48 && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.InStart(Fwd2) == 48
                && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.OutTarget(HD) == 48 && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.InStart(HD) == -48
                && slideOut.Opacity == 0 && slideOut.X == -48 && planIn.Opacity == 0 && planIn.X == 48
                && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.Out(HD, 0) == (1.0, 0.0) && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.In(HD, 1) == (1.0, 0.0));
            var easeOutMid = AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.Out(Fwd2, 0.5);
            var easeInMid = AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.In(Fwd2, 0.5);
            Check("nav2/slide: the old page eases in (still mostly there halfway), the new one eases out (mostly there halfway); 140 ms out, 220 ms in",
                easeOutMid.Opacity > 0.8 && easeInMid.Opacity > 0.8
                && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.OutDuration == Ms(140) && AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.InDuration == Ms(220));

            string navMotionDir = DataDirGuard.NewFolder("nav2");
            var navMotionDb = new LocalDatabase(navMotionDir);
            var navMotionStore = new SqliteJsonDocumentStore(navMotionDb, clock);
            var navMotion = new Motion(navMotionStore);
            await navMotion.SaveAsync(new MotionSettings(MotionSpeed.Off));
            var pageOut = new Avalonia.Controls.Border();
            var pageIn = new Avalonia.Controls.Border();
            int applied = 0;
            var offRun = navMotion.HistorySlide(pageOut, () => { applied++; return pageIn; }, Fwd2);
            Check("nav2/slide: Animations Off = no animation, no transform is applied; the place is put back at once, exactly once",
                offRun.IsDone && offRun.IsApplied && applied == 1 && pageOut.RenderTransform is null && pageIn.RenderTransform is null && pageOut.Opacity == 1 && pageIn.Opacity == 1);
            await navMotion.SaveAsync(new MotionSettings(MotionSpeed.Fast));
            Check("nav2/slide: the speeds follow Settings > Animations (Fast 0.6x, Normal 1x, Slow 1.7x of 140 / 220 ms)",
                navMotion.Scale(AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.OutDuration) == Ms(140) * 0.6
                && navMotion.Scale(AccountabiliBuddy.App.Services.Navigation.HistorySlidePlan.InDuration) == Ms(220) * 0.6);
            // The swipe-direction setting: stored with the motion document (device-local, in the backup's device group), reloaded, applied at once.
            await navMotion.SaveAsync(navMotion.Settings with { Swipe = SwipeStyle.Natural });
            var navMotion2 = new Motion(navMotionStore);
            navMotion2.LoadBlocking();
            var navMotionVm = new AccountabiliBuddy.App.ViewModels.MotionViewModel(navMotion2);
            bool reloadedNatural = navMotion2.Settings.Swipe == SwipeStyle.Natural && navMotion2.Settings.Speed == MotionSpeed.Fast && navMotionVm.SwipeIndex == 1;
            navMotionVm.SwipeIndex = 0;
            await Task.Delay(150);
            var navMotion3 = new Motion(navMotionStore);
            navMotion3.LoadBlocking();
            bool appliedAtOnce = navMotion2.Settings.Swipe == SwipeStyle.Default && navMotion3.Settings.Swipe == SwipeStyle.Default && navMotion3.Settings.Speed == MotionSpeed.Fast;
            var oldDoc = JsonSerializer.Deserialize<MotionSettings>("{\"Speed\":3}");
            Check("nav2/swipe-style: both values are stored in the motion document and reload; the row applies at once (no wait, no lock); an old document without it reads Default",
                reloadedNatural && appliedAtOnce && oldDoc is { Speed: MotionSpeed.Off, Swipe: SwipeStyle.Default }
                && AccountabiliBuddy.App.Services.Backup.DeviceSettingsRegistry.DeviceKeys.Contains("motion")
                && Enum.GetNames<SwipeStyle>().SequenceEqual(["Default", "Natural"]));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            string motionVmCode = TbRead("ViewModels/MotionViewModel.cs");
            string settingsViewXaml = TbRead("Views/SettingsView.axaml");
            int swipeGroup = settingsViewXaml.IndexOf("search:SearchArea.Name=\"Touchpad swipe\"", StringComparison.Ordinal);
            int animGroup = settingsViewXaml.IndexOf("search:SearchArea.Name=\"Animations\"", StringComparison.Ordinal);
            int soundGroup = settingsViewXaml.IndexOf("search:SearchArea.Name=\"Sounds when time is up\"", StringComparison.Ordinal);
            Check("nav2/swipe-style: Settings > On screen & sound has a Touchpad swipe group right after Animations: 'Swipe direction' Default / Natural with its one-line description",
                animGroup > 0 && swipeGroup > animGroup && soundGroup > swipeGroup
                && settingsViewXaml[swipeGroup..soundGroup].Contains("Text=\"Swipe direction\"", StringComparison.Ordinal)
                && settingsViewXaml[swipeGroup..soundGroup].Contains("MotionViewModel.SwipeNames", StringComparison.Ordinal)
                && AccountabiliBuddy.App.ViewModels.MotionViewModel.SwipeNames.SequenceEqual(["Default", "Natural"])
                && AccountabiliBuddy.App.ViewModels.MotionViewModel.SwipeHint.Contains("Natural: swipe left to go back, like a Mac.", StringComparison.Ordinal)
                && AccountabiliBuddy.App.ViewModels.MotionViewModel.SwipeHint.Contains("Default: swipe right to go back", StringComparison.Ordinal)
                && windowCode.Contains("_swipe.Style = Services.Motion.Current?.Settings.Swipe ?? SwipeStyle.Default;", StringComparison.Ordinal)
                && motionVmCode.Contains("_motion.Settings with { Swipe = swipe }", StringComparison.Ordinal));

            string slideRun = TbRead("Services/HistorySlideRun.cs");
            string motionCode = TbRead("Services/Motion.cs");
            Check("nav2/slide: render transforms only (no layout property), a press during a slide finishes it at once, then the next runs",
                slideRun.Contains("TranslateTransform", StringComparison.Ordinal) && !slideRun.Contains("Margin", StringComparison.Ordinal) && !slideRun.Contains(".Width", StringComparison.Ordinal)
                && slideRun.Contains("public void FinishNow()", StringComparison.Ordinal)
                && navVm.Contains("FinishHistoryMove?.Invoke();", StringComparison.Ordinal)
                && navVm.IndexOf("FinishHistoryMove?.Invoke();", StringComparison.Ordinal) < navVm.IndexOf("IsModalOpen?.Invoke() == true", StringComparison.Ordinal)
                && windowCode.Contains("viewModel.FinishHistoryMove = () => _historySlide?.FinishNow();", StringComparison.Ordinal)
                && motionCode.Contains("public HistorySlideRun HistorySlide(Control outgoing, Func<Control> apply, HistoryDirection direction)", StringComparison.Ordinal));
            // The tab's own fade now sits with the page title swap (00d2357d): both are in the !_historyMoving branch; the slide only shows the page.
            int fadeBranch = windowCode.IndexOf("if (!_historyMoving)\n        {\n            PageHeader? incoming = HeaderOn(selected);", StringComparison.Ordinal);
            int fadeElse = fadeBranch > 0 ? windowCode.IndexOf("\n        else\n        {\n            ShowSelected();\n        }", fadeBranch, StringComparison.Ordinal) : -1;
            string fadeBlock = fadeBranch > 0 && fadeElse > fadeBranch ? windowCode[fadeBranch..fadeElse] : string.Empty;
            Check("nav2/slide: every history move raises HistoryNavigating (buttons, mouse keys and Alt+arrows go through Go; the swipe too); the tab's own fade is skipped while the slide puts the place back; tab clicks keep it",
                navVm.Contains("HistoryNavigating?.Invoke(this, navigating);", StringComparison.Ordinal)
                && navVm.Contains("if (!navigating.Handled)", StringComparison.Ordinal)
                && windowCode.Contains("viewModel.HistoryNavigating += OnHistoryNavigating;", StringComparison.Ordinal)
                && fadeBlock.Contains("AccountabiliBuddy.App.Services.Motion.Current?.Enter(Pages.Children[_shownTab], incoming);", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.Matches(windowCode, "Motion\\.Current\\?\\.Enter\\(").Count == 1
                && windowCode.Contains("viewModel.Go(direction);", StringComparison.Ordinal) && windowCode.Contains("viewModel.Go(state.Direction);", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.Matches(windowCode, "viewModel\\.Go\\(").Count == 3);
            Check("nav2/slide: Animations Off leaves the event unhandled (the view model applies it at once)",
                windowCode.Contains("if (Services.Motion.Current is not { IsOn: true } motion)\n        {\n            return;\n        }\n\n        e.Handled = true;", StringComparison.Ordinal));

            // The swipe wiring: wheel events, the guard, the blockers.
            // The popover blocker: the sync popover moved into the title-bar menu (c5e2a2a1), so an open menu is what blocks now.
            Check("nav2/swipe: the window listens to horizontal wheel events (bubble, handled too: a vertical scroller marks them handled), asks the scroll guard and the dialog / prompt / title-bar menu blockers, never navigates on a vertical wheel",
                windowCode.Contains("AddHandler(PointerWheelChangedEvent, OnSwipeWheel, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);", StringComparison.Ordinal)
                && windowCode.Contains("return viewModel.IsModalOpen?.Invoke() == true || viewModel.ShowsLeavePrompt || viewModel.IsSearchOpen;", StringComparison.Ordinal)
                && windowCode.Contains("bool horizontal = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);", StringComparison.Ordinal)
                && windowCode.Contains("if (horizontal && (IsSwipeBlocked(viewModel) || HorizontalScrollGuard.IsInHorizontalScroller(e.Source as Visual)))", StringComparison.Ordinal));

            // The bubble.
            var half = AccountabiliBuddy.App.Services.Navigation.SwipeBubblePlan.For(new AccountabiliBuddy.App.Services.Navigation.SwipeState(SP, HD, 0.5), true);
            var none = AccountabiliBuddy.App.Services.Navigation.SwipeBubblePlan.For(new AccountabiliBuddy.App.Services.Navigation.SwipeState(SP, HD, 0), true);
            var full = AccountabiliBuddy.App.Services.Navigation.SwipeBubblePlan.For(new AccountabiliBuddy.App.Services.Navigation.SwipeState(SP, Fwd2, 1), true);
            var grey = AccountabiliBuddy.App.Services.Navigation.SwipeBubblePlan.For(new AccountabiliBuddy.App.Services.Navigation.SwipeState(SP, HD, 1), false);
            Check("nav2/bubble: 44 px, hidden past the edge at 0, 12 px in at the threshold, opacity follows progress, accent fill only at the threshold, greyed (never filled) with nowhere to go",
                AccountabiliBuddy.App.Services.Navigation.SwipeBubblePlan.Size == 44 && none.Offset == -44 && none.Opacity == 0 && !none.Filled
                && half.Offset > none.Offset && half.Offset < full.Offset && Math.Abs(half.Opacity - 0.5) < 1e-9 && !half.Filled
                && full.Offset == 12 && full.Opacity == 1 && full.Filled && full.Direction == Fwd2
                && grey.Greyed && !grey.Filled && grey.Opacity < 1, $"{none} {half} {full} {grey}");
            int layerAt = windowXaml.IndexOf("x:Name=\"SwipeLayer\"", StringComparison.Ordinal);
            int layerEnd = layerAt > 0 ? windowXaml.IndexOf("</Panel>", layerAt, StringComparison.Ordinal) : -1;
            string layerXaml = layerAt > 0 && layerEnd > layerAt ? windowXaml[layerAt..layerEnd] : string.Empty;
            int bubbleStyleAt = windowXaml.IndexOf("ContentControl#SwipeBubble\">", StringComparison.Ordinal);
            int bubbleStyleEnd = bubbleStyleAt > 0 ? windowXaml.IndexOf("<Style Selector=\"Button.titleNav\">", bubbleStyleAt, StringComparison.Ordinal) : -1;
            string bubbleStyles = bubbleStyleAt > 0 && bubbleStyleEnd > bubbleStyleAt ? windowXaml[bubbleStyleAt..bubbleStyleEnd] : string.Empty;
            Check("nav2/bubble: never takes the mouse (layer and bubble not hit-testable), clipped to the page area, 44 px round, colours from theme tokens only",
                layerXaml.Contains("IsHitTestVisible=\"False\"", StringComparison.Ordinal) && layerXaml.Contains("ClipToBounds=\"True\"", StringComparison.Ordinal)
                && layerXaml.Contains("Width=\"44\" Height=\"44\" CornerRadius=\"22\"", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.Matches(layerXaml, "IsHitTestVisible=\"False\"").Count == 2
                && bubbleStyles.Contains("Ab.Surface", StringComparison.Ordinal) && bubbleStyles.Contains("Ab.Line", StringComparison.Ordinal)
                && bubbleStyles.Contains("Ab.Accent", StringComparison.Ordinal) && bubbleStyles.Contains("Ab.OnAccent", StringComparison.Ordinal) && bubbleStyles.Contains("Ab.Faint", StringComparison.Ordinal)
                && !System.Text.RegularExpressions.Regex.IsMatch(layerXaml + bubbleStyles, "#[0-9A-Fa-f]{6,8}"), layerXaml.Length + " " + bubbleStyles.Length);
            string hardRules = File.ReadAllText(RepoPaths.Root + "/doc/hard-rules.md").Replace("\r\n", "\n");
            Check("nav2/docs: hard-rules' Back / forward (PC) names the chevrons, Alt+arrows, Ctrl+Alt+arrows for columns, the swipe with its scroll rule and the slide",
                hardRules.Contains("\u2039 \u203a", StringComparison.Ordinal) && hardRules.Contains("Ctrl+Alt+\u2190 / Ctrl+Alt+\u2192", StringComparison.Ordinal)
                && hardRules.Contains("two-finger swipe", StringComparison.Ordinal) && hardRules.Contains("scrolls sideways", StringComparison.Ordinal) && hardRules.Contains("slide", StringComparison.Ordinal));
        }

        // Contrast of the arrows on the title bar, 3 themes x light / dark.
        static double TbLuminance(string hex)
        {
            static double Channel(int value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            string h = hex.TrimStart('#');
            if (h.Length == 8)
            {
                h = h[2..];
            }

            return 0.2126 * Channel(Convert.ToInt32(h[..2], 16)) + 0.7152 * Channel(Convert.ToInt32(h[2..4], 16)) + 0.0722 * Channel(Convert.ToInt32(h[4..6], 16));
        }

        static double TbContrast(string a, string b)
        {
            double la = TbLuminance(a);
            double lb = TbLuminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        var contrastLines = new List<string>();
        bool contrastOk = true;
        foreach (string theme in new[] { "Instrument", "NightDesk", "Paper" })
        {
            string themeXaml = TbRead($"Themes/{theme}.axaml");
            List<string> Colors(string key) => System.Text.RegularExpressions.Regex.Matches(themeXaml, $"<Color x:Key=\"{key}\">(#[0-9A-Fa-f]{{6,8}})</Color>")
                .Select(match => match.Groups[1].Value).ToList();
            List<string> bgs = Colors("Ab.BgColor");
            List<string> inks = Colors("Ab.InkColor");
            List<string> faints = Colors("Ab.FaintColor");
            contrastOk &= bgs.Count == 2 && inks.Count == 2 && faints.Count == 2;
            for (int mode = 0; mode < 2 && mode < bgs.Count && mode < inks.Count && mode < faints.Count; mode++)
            {
                double ink = TbContrast(inks[mode], bgs[mode]);
                double faint = TbContrast(faints[mode], bgs[mode]);
                contrastLines.Add($"{theme}-{(mode == 0 ? "light" : "dark")} lit {ink:0.0}:1, greyed {faint:0.0}:1");
                contrastOk &= ink >= 4.5 && faint >= 1.8 && ink - faint >= 4;
            }
        }

        Check("tbfix/contrast: lit arrows (Ink) reach 4.5:1 on the title bar in all 6 theme x mode combos; greyed ones (Faint) stay visible but clearly dimmer",
            contrastOk, string.Join("; ", contrastLines));
        Console.WriteLine("  tbfix/contrast: " + string.Join("; ", contrastLines));

        // The session control: right, next to the synced devices, with one footprint in every state.
        // Owner 2026-11-27 (81bb1e5e): right to left the window buttons, the title-bar menu (which took the synced devices' place, c5e2a2a1),
        // the noise control, then the session control; the right group has no lines between its parts any more.
        int sessionAt = windowXaml.IndexOf("x:Name=\"SessionControl\"", StringComparison.Ordinal);
        int sessionTagEnd = sessionAt > 0 ? windowXaml.IndexOf("/>", sessionAt, StringComparison.Ordinal) : -1;
        string sessionTag = sessionAt > 0 && sessionTagEnd > sessionAt ? windowXaml[sessionAt..sessionTagEnd] : string.Empty;
        int noiseSlotAt = windowXaml.IndexOf("x:Name=\"NoiseSlot\"", StringComparison.Ordinal);
        int endAt = windowXaml.IndexOf("x:Name=\"TitleBarEnd\"", StringComparison.Ordinal);
        int menuAt = windowXaml.IndexOf("x:Name=\"TitleMenuButton\"", StringComparison.Ordinal);
        int barEnd = windowXaml.IndexOf("</controls:TitleBarLayout>", StringComparison.Ordinal);
        Check("tbfix/session: the session control sits in the right group just before the noise control, then the title-bar menu; no centring left",
            sessionAt > 0 && sessionTag.Contains("controls:TitleBarLayout.Slot=\"End\"", StringComparison.Ordinal)
            && sessionTag.Contains("DataContext=\"{Binding SessionControl}\"", StringComparison.Ordinal)
            && noiseSlotAt > sessionAt && endAt > noiseSlotAt && menuAt > endAt && barEnd > menuAt
            && windowXaml[sessionTagEnd..noiseSlotAt].IndexOf("controls:TitleBarLayout.Slot=", StringComparison.Ordinal) < 0
            && !Enum.GetNames<AccountabiliBuddy.App.Controls.TitleBarSlot>().Contains("Center"));
        string sessionCode = TbRead("Views/SessionControlView.axaml.cs");
        string sessionXaml = TbRead("Views/SessionControlView.axaml");
        string sessionVm = TbRead("ViewModels/SessionControlViewModel.cs");
        Check("tbfix2/session: the footprint is only what the state needs (the Start pill or Ended button alone; in a session the ring, time, ⋯ and the compact extras), and in a session it only grows",
            sessionCode.Contains("double natural = Math.Max(full.Width, resting + naturalExtras);", StringComparison.Ordinal)
            && sessionCode.Contains("_highWater = Math.Max(_highWater, natural);", StringComparison.Ordinal)
            && !sessionCode.Contains("FootprintWidth", StringComparison.Ordinal));
        Check("tbfix2/session: a session start or end eases the footprint over 200 ms (ease-out); with Animations Off it changes at once and the left group fades in",
            sessionCode.Contains("TimeSpan.FromMilliseconds(200)", StringComparison.Ordinal) && sessionCode.Contains("1 - Math.Pow(1 - t, 3)", StringComparison.Ordinal)
            && sessionCode.Contains("if (Services.Motion.Current is { IsOn: false })", StringComparison.Ordinal)
            && sessionCode.Contains("FootprintSnapped?.Invoke(this, EventArgs.Empty)", StringComparison.Ordinal)
            && windowCode.Contains("SessionControl.FootprintSnapped += (_, _) => FadeInTitleBarStart();", StringComparison.Ordinal));
        // The cemented slot (owner 2026-11-27, 81bb1e5e): the control always takes its whole slot and its extras open leftwards inside it,
        // each shown whole or left out, so what it shows never reaches past its slot into the noise control.
        Check("tbfix2/session: the footprint never gets narrower than what the control shows (the open extras never spill over the noise control: they get only the slot's free room, whole or not at all)",
            sessionCode.Contains("double free = room - resting;", StringComparison.Ordinal)
            && sessionCode.Contains("double openExtras = !pillShown ? 0\n            : free >= naturalExtras - 0.5 ? naturalExtras\n            : free >= stepAway ? stepAway\n            : 0;", StringComparison.Ordinal)
            && sessionCode.Contains("double rowWidth = pillShown ? openExtras : double.NaN;", StringComparison.Ordinal)
            && sessionCode.Contains("double extras = _open ? _extrasTarget : 0;", StringComparison.Ordinal)
            && sessionCode.Contains("Size given = base.MeasureOverride(new Size(room, availableSize.Height));\n        return new Size(room, given.Height);", StringComparison.Ordinal)
            && sessionTag.Contains("controls:TitleBarLayout.CementedWidth=", StringComparison.Ordinal));
        Check("tbfix2/extras: Step away is an icon with its name in the tooltip and accessible name; the end time is short (\"ends 11:20\") with the full one in its tooltip",
            sessionXaml.Contains("Command=\"{Binding MainActionCommand}\" ToolTip.Tip=\"{Binding MainActionText}\"", StringComparison.Ordinal)
            && sessionXaml.Contains("AutomationProperties.Name=\"{Binding MainActionText}\"", StringComparison.Ordinal)
            && !sessionXaml.Contains("<TextBlock Text=\"{Binding MainActionText}\"", StringComparison.Ordinal)
            && sessionXaml.Contains("Text=\"{Binding EndsShortText}\" ToolTip.Tip=\"{Binding EndsText}\"", StringComparison.Ordinal)
            && sessionVm.Contains("ToString(\"h:mm\", CultureInfo.InvariantCulture)", StringComparison.Ordinal)
            && sessionVm.Contains("EndsShortText = EndsFor(state, now, zone, at => ShortClock(at, zone));", StringComparison.Ordinal));
        // Rule 7's title-bar note: the owner's cemented session slot of 2026-11-27 (81bb1e5e), which replaced the 2026-11-14 exception.
        string rules = File.ReadAllText(RepoPaths.Root + "/doc/hard-rules.md").Replace("\r\n", "\n");
        int rule7At = rules.IndexOf("7. **Session start or end keeps the layout.**", StringComparison.Ordinal);
        int rule7End = rule7At > 0 ? rules.IndexOf("\n### ", rule7At, StringComparison.Ordinal) : -1;
        string rule7 = rule7At > 0 && rule7End > rule7At ? rules[rule7At..rule7End] : string.Empty;
        Check("tbfix2/docs: hard-rules › UI rule 7 records the owner's cemented title-bar session slot (it replaced the 2026-11-14 exception): full width always, extras only whole in the free room, never over the noise control",
            rule7.Contains("**The PC title bar: a cemented session slot (owner 2026-11-27; replaces the owner-approved exception of 2026-11-14", StringComparison.Ordinal)
            && rule7.Contains("The title bar keeps its layout too.", StringComparison.Ordinal)
            && rule7.Contains("each always takes its slot's full width, which depends only on the window's width", StringComparison.Ordinal)
            && rule7.Contains("open leftwards into the slot's free room and are shown only whole", StringComparison.Ordinal)
            && rule7.Contains("never trimmed, so they never spill over the noise control and opening them moves nothing", StringComparison.Ordinal)
            && !rule7.Contains("eases over about 200 ms", StringComparison.Ordinal) && !rule7.Contains("takes only the room its state needs", StringComparison.Ordinal),
            rule7.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // The layout, on a model of the bar as rebuilt (owner 2026-11-27, 81bb1e5e): the left group is back / forward │ the app name and its
        // mode badge; the sound name is no longer in it but in the noise control's cemented slot at the right. A narrower window takes the
        // noise slot down first, then the session slot, each to its floor, and only then the app name. The slot widths are the ones
        // MainWindow.axaml sets; the right group (title-bar menu and window buttons) is a 190 wide box.
        int noiseTagEnd = noiseSlotAt > 0 ? windowXaml.IndexOf(">", noiseSlotAt, StringComparison.Ordinal) : -1;
        string noiseTag = noiseSlotAt > 0 && noiseTagEnd > noiseSlotAt ? windowXaml[noiseSlotAt..noiseTagEnd] : string.Empty;
        bool slotsAsBuilt = sessionTag.Contains("controls:TitleBarLayout.CementedWidth=\"330\"", StringComparison.Ordinal)
            && sessionTag.Contains("controls:TitleBarLayout.CementedMinWidth=\"212\" controls:TitleBarLayout.GiveWayOrder=\"2\"", StringComparison.Ordinal)
            && noiseTag.Contains("controls:TitleBarLayout.CementedWidth=\"228\" controls:TitleBarLayout.CementedMinWidth=\"212\"", StringComparison.Ordinal)
            && noiseTag.Contains("controls:TitleBarLayout.GiveWayOrder=\"1\"", StringComparison.Ordinal)
            && windowXaml.Contains("<TextBlock x:Name=\"BrandName\" controls:GiveWayPanel.Order=\"1\" controls:GiveWayPanel.HideBelow=\"44\"", StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.Matches(windowXaml, "controls:GiveWayPanel.Order=").Count == 1;
        var nowStart = new AccountabiliBuddy.App.Controls.GiveWayPanel();
        var nowNav = new TitleBarFixedBox(56);
        var nowLine = new TitleBarFixedBox(19);
        var nowName = new TitleBarFixedBox(110);
        var nowBadge = new TitleBarFixedBox(36);
        AccountabiliBuddy.App.Controls.GiveWayPanel.SetIsDivider(nowLine, true);
        AccountabiliBuddy.App.Controls.GiveWayPanel.SetOrder(nowName, 1);
        AccountabiliBuddy.App.Controls.GiveWayPanel.SetHideBelow(nowName, 44);
        nowStart.Children.AddRange([nowNav, nowLine, nowName, nowBadge]);
        var nowSession = new TitleBarFixedBox(400);
        var nowNoise = new TitleBarFixedBox(400);
        var nowEnd = new TitleBarFixedBox(190);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetCementedWidth(nowSession, 330);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetCementedMinWidth(nowSession, 212);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetGiveWayOrder(nowSession, 2);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetCementedWidth(nowNoise, 228);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetCementedMinWidth(nowNoise, 212);
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetGiveWayOrder(nowNoise, 1);
        var nowBar = new AccountabiliBuddy.App.Controls.TitleBarLayout();
        AccountabiliBuddy.App.Controls.TitleBarLayout.SetSlot(nowStart, AccountabiliBuddy.App.Controls.TitleBarSlot.Start);
        foreach (Avalonia.Controls.Control endChild in new Avalonia.Controls.Control[] { nowSession, nowNoise, nowEnd })
        {
            AccountabiliBuddy.App.Controls.TitleBarLayout.SetSlot(endChild, AccountabiliBuddy.App.Controls.TitleBarSlot.End);
        }

        nowBar.Children.AddRange([nowStart, nowSession, nowNoise, nowEnd]);
        (double Noise, double Session, double Name, double NavWidth, double Badge, double StartRight, double SessionLeft, double NoiseLeft, double SessionRight) LayOutNow(double width)
        {
            nowBar.InvalidateMeasure();
            nowStart.InvalidateMeasure();
            foreach (Avalonia.Controls.Control child in nowStart.Children)
            {
                child.InvalidateMeasure();
            }

            nowBar.Measure(new Avalonia.Size(width, 40));
            nowBar.Arrange(new Avalonia.Rect(0, 0, width, 40));
            return (nowNoise.Bounds.Width, nowSession.Bounds.Width, nowName.Bounds.Width, nowNav.Bounds.Width, nowBadge.Bounds.Width,
                nowStart.Bounds.Right, nowSession.Bounds.X, nowNoise.Bounds.X, nowSession.Bounds.Right);
        }

        var nowWide = LayOutNow(1100);
        var nowMid = LayOutNow(1000);
        var nowSmallest = LayOutNow(901);
        var nowBelow = LayOutNow(850);
        var nowSqueezed = LayOutNow(800);
        double squeezedLine = nowLine.Opacity;
        bool nowNeverOverlaps = new[] { nowWide, nowMid, nowSmallest, nowBelow, nowSqueezed }
            .All(laid => laid.StartRight <= laid.SessionLeft + 0.5 && laid.SessionRight <= laid.NoiseLeft + 0.5);
        var nowWidest = LayOutNow(1440);
        Check("tbfix/layout: wide, nothing gives way and the session control's right edge sits against the noise control, whose right edge sits against the right group",
            slotsAsBuilt && nowWidest.Name == 110 && nowWidest.Noise == 228 && nowWidest.Session == 330
            && Math.Abs(nowWidest.SessionRight - nowWidest.NoiseLeft) < 0.5 && Math.Abs(nowWidest.NoiseLeft + nowWidest.Noise - (1440 - 190)) < 0.5
            && nowWidest.StartRight <= nowWidest.SessionLeft, nowWidest.ToString());
        Check("tbfix/layout: narrower, the sound name gives way first (the noise slot, to its floor), then the session slot, last the app name; back / forward keep their size",
            slotsAsBuilt
            && nowWide.Noise == 228 && nowWide.Session == 330 && nowWide.Name == 110
            && nowMid.Noise is < 228 and > 212 && nowMid.Session == 330 && nowMid.Name == 110
            && nowSmallest.Noise == 212 && nowSmallest.Session is < 330 and > 212 && nowSmallest.Name == 110
            && nowBelow.Noise == 212 && nowBelow.Session == 212 && nowBelow.Name is >= 44 and < 110
            && new[] { nowWide, nowMid, nowSmallest, nowBelow, nowSqueezed }.All(laid => laid.NavWidth == 56) && nowNeverOverlaps,
            $"1100: {nowWide} / 1000: {nowMid} / 901: {nowSmallest} / 850: {nowBelow}");
        Check("tbfix2/layout: an app name squeezed below 44 is left out (no lone \"…\"); back / forward and the mode badge keep their size",
            slotsAsBuilt && nowSqueezed.Name == 0 && nowSqueezed.NavWidth == 56 && nowSqueezed.Badge == 36 && nowSqueezed.Noise == 212 && nowSqueezed.Session == 212
            && nowSqueezed.StartRight <= nowSqueezed.SessionLeft + 0.5, nowSqueezed.ToString());
        Check("tbfix/layout: at 901 the left group stops before the session control and keeps the app name whole, the right edges stay (session against the noise control, noise against the right group), and the 1 px line stays while the badge follows it",
            slotsAsBuilt && nowSmallest.StartRight <= nowSmallest.SessionLeft + 0.5 && nowSmallest.Name == 110 && nowSmallest.Session >= 212
            && Math.Abs(nowSmallest.SessionRight - nowSmallest.NoiseLeft) < 0.5 && Math.Abs(nowSmallest.NoiseLeft + nowSmallest.Noise - (901 - 190)) < 0.5
            && squeezedLine == 1, $"{nowSmallest}, line at 800: {squeezedLine}");
        // What the slots show changing (the Start pill alone instead of a running pill; a short sound name) moves nothing: cemented.
        nowSession.Natural = 216;
        nowNoise.Natural = 120;
        var nowIdle = LayOutNow(901);
        Check("tbfix/layout: a narrower end child keeps the same right edge (the control's cemented slot neither grows nor shrinks with what it shows, and the noise slot doesn't move)",
            Math.Abs(nowIdle.SessionRight - nowSmallest.SessionRight) < 0.5 && Math.Abs(nowIdle.SessionLeft - nowSmallest.SessionLeft) < 0.5
            && Math.Abs(nowIdle.NoiseLeft - nowSmallest.NoiseLeft) < 0.5 && nowIdle.Noise == nowSmallest.Noise,
            $"{nowIdle} vs {nowSmallest}");
        Check("tbfix2/layout: at 901 with only the Start pill showing, the noise slot keeps at least its floor (212: a short sound name, room for the headphones notice)",
            slotsAsBuilt && nowIdle.Noise >= 212 && nowIdle.StartRight <= nowIdle.SessionLeft + 0.5, nowIdle.ToString());

        // The headphones notice in the name box.
        var plan = new AccountabiliBuddy.App.ViewModels.NoticeMarqueePlan(100, 250, reducedMotion: false);
        var fits = new AccountabiliBuddy.App.ViewModels.NoticeMarqueePlan(300, 250, reducedMotion: false);
        var still = new AccountabiliBuddy.App.ViewModels.NoticeMarqueePlan(100, 250, reducedMotion: true);
        double scrollEnd = 0.25 + 0.6 + 150 / 50.0;
#pragma warning disable CS8793 // NoticeMarqueePlan.Speed is a constant: the range test is the check
        Check("tbfix/notice: scrolls once at 50 DIP/s after a short pause, until its end is in the box, lingers 2 s, fades out; then the name is back",
            AccountabiliBuddy.App.ViewModels.NoticeMarqueePlan.Speed is >= 40 and <= 60 && plan.Travel == 150
            && plan.Offset(0.5) == 0 && Math.Abs(plan.Offset(0.85 + 1) + 50) < 0.01 && Math.Abs(plan.Offset(scrollEnd + 1) + 150) < 0.01
            && plan.Opacity(scrollEnd + 1.5) == 1 && Math.Abs(plan.Duration - (scrollEnd + 2 + 0.25)) < 0.01 && plan.Opacity(plan.Duration) == 0
            && plan.Opacity(0.1) is > 0 and < 1, $"duration {plan.Duration}");
#pragma warning restore CS8793
        Check("tbfix/notice: a notice that fits doesn't scroll; reduced motion (Animations Off) never scrolls, it fades in and out",
            fits.Travel == 0 && fits.Offset(3) == 0 && still.Travel == 0 && still.Offset(2) == 0 && still.Opacity(0.1) is > 0 and < 1
            && still.Opacity(2) == 1 && still.Opacity(still.Duration - 0.1) is > 0 and < 1);
        string noiseXaml = TbRead("Views/TitleBarNoiseView.axaml");
        string noiseCode = TbRead("Views/TitleBarNoiseView.axaml.cs");
        string noiseService = TbRead("Services/NoisePlayerService.cs");
        Check("tbfix/notice: the name box shows the name only (NameText, never the notice), the notice is on a Canvas that asks for no width, and the box's tooltip holds the full notice",
            noiseXaml.Contains("Text=\"{Binding NameText}\"", StringComparison.Ordinal) && !noiseXaml.Contains("{Binding TrackText}", StringComparison.Ordinal)
            && noiseXaml.Contains("<Canvas x:Name=\"NoticeCanvas\" IsHitTestVisible=\"False\">", StringComparison.Ordinal)
            && noiseCode.Contains("ToolTip.SetTip(NameBox, NoisePlayerViewModel.HeadphonesNoticeText);", StringComparison.Ordinal)
            && AccountabiliBuddy.App.ViewModels.NoisePlayerViewModel.HeadphonesNoticeText == "Locked to headphones \u00b7 connect headphones");
        Check("tbfix/notice: shown each time the lock stops or refuses play (the service raises HeadphonesNeeded with every 'Connect headphones'), never on a loop",
            noiseService.Contains("if (notice == ConnectHeadphonesNotice)\n        {\n            HeadphonesNeeded?.Invoke(this, EventArgs.Empty);", StringComparison.Ordinal)
            && noiseCode.Contains("if (_notice is not null || NameBox.Bounds.Width < NarrowestNoticeBox)", StringComparison.Ordinal)
            && noiseCode.Contains("if (seconds >= _notice.Duration)\n        {\n            EndNotice();", StringComparison.Ordinal));
    }
}
