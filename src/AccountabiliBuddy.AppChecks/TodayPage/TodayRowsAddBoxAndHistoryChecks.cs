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

/// <summary>PC fixes (owner, 0.1.132 testing): Today rows like the boards, the add box, History.</summary>
internal static class TodayRowsAddBoxAndHistoryChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var sessions = w.Sessions;
        string fixApp = RepoPaths.Root + "/src/AccountabiliBuddy.App";
        string FixRead(string relative) => File.ReadAllText(Path.Combine(fixApp, relative)).Replace("\r\n", "\n");
        var fixKey = new AccountabiliBuddy.App.ViewModels.TaskRowKey(AccountabiliBuddy.App.ViewModels.TaskRowKind.Session, Guid.NewGuid());
        var blue = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Colors.Blue);

        var stepRow = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Fix tray icon blur at 125%", string.Empty, (_, _) => { })
        {
            StepLetter = "b", StepSourceTitle = "Electron App - Testing, Polishing…", StepSourceLabel = "ePT", StepSourceBrush = blue, StepSourceId = "142b",
        };
        Check("todayfix/line: a step reads '↳ <task> · ● <label> · 142b', its letter chip before the title",
            stepRow.TodayLineText == "↳ Electron App - Testing, Polishing… · ● ePT · 142b" && stepRow.HasStepLetter && stepRow.HasTodayLine
            && stepRow.ShowsTodayDotAfterParent && stepRow.ShowsTodayDotBeforeTail && ReferenceEquals(stepRow.TodayLabelBrush, blue), stepRow.TodayLineText);
        var stepNoLabel = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Step", string.Empty, (_, _) => { })
        {
            StepLetter = "c", StepSourceTitle = "Parent", StepSourceId = "7c",
        };
        var stepBare = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Step", string.Empty, (_, _) => { }) { StepLetter = "a", StepSourceTitle = "Parent" };
        var stepLabelOnly = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Step", string.Empty, (_, _) => { })
        {
            StepLetter = "a", StepSourceTitle = "Parent", StepSourceLabel = "ePT",
        };
        Check("todayfix/line: a step with no label, no number, or neither leaves the part out with its dot (no stray dots)",
            stepNoLabel.TodayLineText == "↳ Parent · 7c" && stepNoLabel.ShowsTodayDotAfterParent && !stepNoLabel.ShowsTodayDotBeforeTail && !stepNoLabel.HasTodayLabel
            && stepBare.TodayLineText == "↳ Parent" && !stepBare.ShowsTodayDotAfterParent && !stepBare.ShowsTodayDotBeforeTail
            && stepLabelOnly.TodayLineText == "↳ Parent · ● ePT" && stepLabelOnly.ShowsTodayDotAfterParent && !stepLabelOnly.ShowsTodayDotBeforeTail,
            $"{stepNoLabel.TodayLineText} | {stepBare.TodayLineText} | {stepLabelOnly.TodayLineText}");
        var plain = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Camera Documentation & Modification", "25 min", (_, _) => { })
        {
            CategoryName = "ePT", CategoryBrush = blue, TimeText = "25 min",
        };
        var plainNoLabel = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Plain", "25 min", (_, _) => { });
        var plainNoTime = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Plain", string.Empty, (_, _) => { }) { CategoryName = "ePT", CategoryBrush = blue };
        var plainNothing = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Plain", string.Empty, (_, _) => { });
        // Owner 2026-11-23 (43c657f2): every row's line starts after the ↳ icon, a task's too, so its words start with "↳ ".
        Check("todayfix/line: a plain task reads '↳ ● <label> · 25 min', with its time also at the right",
            plain.TodayLineText == "↳ ● ePT · 25 min" && !plain.HasTodayParent && plain.ShowsTodayDotBeforeTail && !plain.ShowsTodayDotAfterParent && plain.HasTimeText,
            plain.TodayLineText);
        Check("todayfix/line: no label = '↳ 25 min' alone; no time = '↳ ● <label>' alone; neither = no line at all",
            plainNoLabel.TodayLineText == "↳ 25 min" && !plainNoLabel.ShowsTodayDotBeforeTail && plainNoLabel.HasTodayLine
            && plainNoTime.TodayLineText == "↳ ● ePT" && !plainNoTime.ShowsTodayDotBeforeTail && plainNoTime.HasTodayLine
            && plainNothing.TodayLineText.Length == 0 && !plainNothing.HasTodayLine,
            $"{plainNoLabel.TodayLineText} | {plainNoTime.TodayLineText} | '{plainNothing.TodayLineText}'");
        var flagged = new AccountabiliBuddy.App.ViewModels.TaskListRowViewModel(fixKey, "Late", "25 min", (_, _) => { })
        {
            Bits =
            [
                new AccountabiliBuddy.App.ViewModels.TaskRowBit("#tag", IsChip: true),
                new AccountabiliBuddy.App.ViewModels.TaskRowBit("Overdue 3 d", Tone: AccountabiliBuddy.App.ViewModels.TaskRowBitTone.Amber),
                new AccountabiliBuddy.App.ViewModels.TaskRowBit(string.Empty, OpensConflict: true),
            ],
        };
        Check("todayfix/line: Today's line keeps the amber Overdue pill and the sync-problem cloud (only those of the detail line's pieces)",
            flagged.HasTodayFlags && flagged.TodayFlags.Count == 2 && flagged.TodayFlags[0].Text == "Overdue 3 d" && flagged.TodayFlags[1].OpensConflict && !plain.HasTodayFlags);
        var finishedRow = plain.WithSubText("3:00 PM · 10 min before");
        Check("todayfix/line: a Reminders due today row keeps its label and reads its reminder as the last part",
            finishedRow.TodayLineText == "↳ ● ePT · 3:00 PM · 10 min before", finishedRow.TodayLineText);

        Check("todayfix/header: 'This session' reads '3 ready · 60 min' before a session and '1/3 · 75 min' in one",
            AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(false, 0, 3, 3, 60) == "3 ready · 60 min"
            && AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(true, 1, 3, 0, 75) == "1/3 · 75 min");
        Check("todayfix/header: no time limits = no total; nothing ready = no words; long totals read in hours",
            AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(false, 0, 3, 2, 0) == "2 ready"
            && AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(false, 0, 3, 0, 0).Length == 0
            && AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(true, 3, 3, 0, 0) == "3/3"
            && AccountabiliBuddy.App.ViewModels.TodaySessionHint.Of(true, 2, 3, 0, 135) == "2/3 · 2h 15m");

        string fixRowXaml = FixRead("Views/TaskRowView.axaml");
        string fixTodayXaml = FixRead("Views/TodayView.axaml");
        string fixSectionXaml = FixRead("Views/TaskSectionView.axaml");
        string fixTasksVm = FixRead("ViewModels/TasksViewModel.cs");
        string fixSessionVm = FixRead("ViewModels/TasksViewModel.Session.cs");
        string fixRowsVm = FixRead("ViewModels/TasksViewModel.Rows.cs");
        Check("todayfix/view: Today marks its list 'todayRows'; there the row draws the indented line (parent, dot, label, tail, flags) and hides the Tasks page's lines and the label slot",
            fixTodayXaml.Contains("x:Name=\"TaskList\" Classes=\"todayRows\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Panel Classes=\"todayOnly rowSub\">", StringComparison.Ordinal)
            // PC design-fix round 2: the "↳" is an icon and the parent's title trims only when the line runs out of room.
            && fixRowXaml.Contains("<mi:MaterialIcon Kind=\"SubdirectoryArrowRight\" Width=\"12\" Height=\"12\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("Text=\"{Binding StepSourceTitle}\" FontSize=\"12\" controls:PriorityRowPanel.Shrinks=\"True\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("Fill=\"{Binding TodayLabelBrush}\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("Text=\"{Binding TodayTail}\"", StringComparison.Ordinal) && fixRowXaml.Contains("ItemsSource=\"{Binding TodayFlags}\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("IsVisible=\"{Binding ShowsTodayDotAfterParent}\"", StringComparison.Ordinal) && fixRowXaml.Contains("IsVisible=\"{Binding ShowsTodayDotBeforeTail}\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"Panel.todayOnly\">\n            <Setter Property=\"IsVisible\" Value=\"False\" />", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.tasksOnly\">\n            <Setter Property=\"IsVisible\" Value=\"False\" />", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.categorySlot\">\n            <Setter Property=\"IsVisible\" Value=\"False\" />", StringComparison.Ordinal)
            // The Tasks page's lines: the label pill before the title, the Shelf column's line (Tasks redesign 4c, 46481841), the plain
            // sub-line, the step line and the detail line; all five sit in tasksOnly panels.
            && System.Text.RegularExpressions.Regex.Matches(fixRowXaml, "<Panel Classes=\"tasksOnly\"").Count == 5
            && fixRowXaml.Contains("<Panel Classes=\"tasksOnly\" DockPanel.Dock=\"Left\">\n                            <Button Classes=\"labelPill\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Panel Classes=\"tasksOnly\">\n                        <Grid Classes=\"rowSub\" ColumnDefinitions=\"Auto,*\" Margin=\"0,1,0,0\">", StringComparison.Ordinal));
        Check("todayfix/view: outside Today nothing changed for the Tasks page (the Today line is hidden by default; the styles need the todayRows ancestor)",
            !FixRead("Views/TasksView.axaml").Contains("todayRows", StringComparison.Ordinal) && !FixRead("Views/TaskColumnView.axaml").Contains("todayRows", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"TextBlock.mainTitle\">\n            <Setter Property=\"FontSize\" Value=\"14.5\" />\n            <Setter Property=\"FontWeight\" Value=\"Medium\" />", StringComparison.Ordinal));
        Check("todayfix/view: on Today the row's tools show on hover or keyboard focus only (each :pointerover rule has a :focus-within twin), floating so the time keeps its place",
            fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Border.rowTools\">", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.listItem:pointerover Border.rowTools\">", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.listItem:focus-within Border.rowTools\">", StringComparison.Ordinal));
        Check("todayfix/view: the running row keeps its tint, Now badge and open steps, with a 16 semibold title and an accent number",
            fixRowXaml.Contains("Classes.now=\"{Binding IsNow}\"", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.listItem.now TextBlock.mainTitle\">\n            <Setter Property=\"FontSize\" Value=\"16\" />\n            <Setter Property=\"FontWeight\" Value=\"SemiBold\" />", StringComparison.Ordinal)
            && fixRowXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.listItem.now TextBlock.rowNumber\">", StringComparison.Ordinal)
            && fixRowXaml.Contains("ItemsSource=\"{Binding NowSteps}\"", StringComparison.Ordinal) && fixRowXaml.Contains("<Border Classes=\"nowBadge\"", StringComparison.Ordinal));
        Check("todayfix/view: Today's headers follow the boards: no chevron or pin on This session, small › and no icon on the folded sections, 13 px muted titles",
            fixSectionXaml.Contains("<Style Selector=\"StackPanel.todayRows StackPanel.session mi|MaterialIcon.chevron\">\n            <Setter Property=\"IsVisible\" Value=\"False\" />", StringComparison.Ordinal)
            && fixSectionXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.pinSlot\">", StringComparison.Ordinal)
            && fixSectionXaml.Contains("<Style Selector=\"StackPanel.todayRows Panel.smallIconSlot\">", StringComparison.Ordinal)
            && fixSectionXaml.Contains("<Style Selector=\"StackPanel.todayRows TextBlock.sectionTitle\">\n            <Setter Property=\"FontSize\" Value=\"13\" />", StringComparison.Ordinal)
            && fixSectionXaml.Contains("Classes.session=\"{Binding IsSessionSection}\"", StringComparison.Ordinal));
        Check("todayfix/data: the header's total is the open tasks' time limits (queued ones left out before a session); in a session a row falls back to the checklist's time limit and the number last read",
            fixTasksVm.Contains("string sessionHint = TodaySessionHint.Of(live, _tasks.ActionsUsed, _tasks.ActionCap, readyActions, sessionMinutes);", StringComparison.Ordinal)
            && fixTasksVm.Contains(".Where(task => !task.IsDone && (live || !queuedRows.Any(row => row.Id == task.Id)))", StringComparison.Ordinal)
            && fixTasksVm.Contains("RememberNumbers(stored.Values);", StringComparison.Ordinal)
            && fixSessionVm.Contains("checklistMinutes: task.EstimateMinutes);", StringComparison.Ordinal)
            // #50: a session's focused steps are lines under their task's row (no step rows of their own), so the number last read is the row's.
            && fixRowsVm.Contains("string number = NumberTextOf(key.Id, item);", StringComparison.Ordinal)
            && fixRowsVm.Contains("(item?.EstimateMinutes ?? checklistMinutes) is int minutes", StringComparison.Ordinal));

        // The add box.
        var addHost = System.Reflection.DispatchProxy.Create<AccountabiliBuddy.App.ViewModels.IAddBoxHost, AddBoxHostProxy>();
        var addBox = new AccountabiliBuddy.App.ViewModels.AddBoxViewModel(addHost, AccountabiliBuddy.App.ViewModels.AddBoxKind.Main);
        int leaves = 0;
        addBox.LeaveRequested += (_, _) => leaves++;
        bool restingFirst = addBox.IsResting && !addBox.IsExpanded;
        addBox.SetFocused(true);
        addBox.Text = "Buy stamps";
        bool wide = addBox.IsExpanded && !addBox.IsResting && !addBox.IsLeftover;
        addBox.Escape();
        bool escAsksToLeave = leaves == 1 && addBox.Text == "Buy stamps";
        addBox.SetFocused(false);
        bool draft = !addBox.IsExpanded && addBox.IsLeftover && addBox.Text == "Buy stamps";
        addBox.SetFocused(true);
        bool wideAgain = addBox.IsExpanded && addBox.Text == "Buy stamps";
        Check("addbox/collapse: Esc asks the box to let go and keeps what was typed; unfocused it is the pill with the draft; focus widens it again with the draft",
            restingFirst && wide && escAsksToLeave && draft && wideAgain, $"{restingFirst} {wide} {escAsksToLeave} {draft} {wideAgain}");
        string addXaml = FixRead("Views/AddBoxView.axaml");
        string addCode = FixRead("Views/AddBoxView.axaml.cs");
        string addInput = FixRead("Views/AddBoxInput.cs");
        // Tasks redesign 4a.35-4a.36 (556a8582): the pill fills the add row at rest and in use, so its width never changes at all.
        List<string> addPillStyles = System.Text.RegularExpressions.Regex.Matches(addXaml, "<Style Selector=\"Border\\.addPill[^\"]*\">(.*?)</Style>",
                System.Text.RegularExpressions.RegexOptions.Singleline)
            .Select(match => match.Groups[1].Value).ToList();
        Check("addbox/collapse: the pill is as wide at rest (empty or a draft) as in use: it fills the add row either way, so nothing else moves",
            addXaml.Contains("<Style Selector=\"Border.addPill\">\n            <Setter Property=\"HorizontalAlignment\" Value=\"Stretch\" />", StringComparison.Ordinal)
            && addPillStyles.Count >= 2
            && addPillStyles.All(style => !style.Contains("Property=\"Width\"", StringComparison.Ordinal) && !style.Contains("MaxWidth", StringComparison.Ordinal)
                && !style.Contains("Property=\"HorizontalAlignment\" Value=\"Left\"", StringComparison.Ordinal))
            && addXaml.Contains("<Border x:Name=\"Pill\" Classes=\"addPill\" Classes.resting=\"{Binding IsResting}\" Classes.expanded=\"{Binding IsExpanded}\"", StringComparison.Ordinal)
            && !System.Text.RegularExpressions.Regex.IsMatch(addXaml, "<Border x:Name=\"Pill\"[^>]*\\b(Width|MaxWidth)="),
            string.Join(" | ", addPillStyles.Select(style => style.Trim())));
        Check("addbox/collapse: a press anywhere off the box (seen at the window, handled or not) lets go of the keyboard; a press inside it, or while its own menu is open, doesn't",
            addCode.Contains("_topLevel?.AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);", StringComparison.Ordinal)
            && addCode.Contains("if (Box.IsFocused && !IsInside(e.Source as Avalonia.Visual))\n        {\n            _input.Leave();", StringComparison.Ordinal)
            && addCode.Contains("_topLevel?.RemoveHandler(PointerPressedEvent, OnAnyPointerPressed);", StringComparison.Ordinal)
            && addInput.Contains("if (_box.IsFocused && !_menuOpen)\n        {\n            TopLevel.GetTopLevel(_box)?.FocusManager?.Focus(null);", StringComparison.Ordinal)
            && addInput.Contains("_model.LeaveRequested += OnLeaveRequested;", StringComparison.Ordinal));
        Check("addbox/collapse: Enter still adds (Submit), and a bin's box or the jot still closes on Esc",
            // #44: the queued "@" / "#" list catches up with the text first (RunPendingTyped), then Enter picks from it or adds.
            addInput.Contains("case Key.Enter when e.KeyModifiers == KeyModifiers.None:\n                RunPendingTyped(model);\n                if (!model.PickSelectedSuggestion())\n                {\n                    model.SubmitCommand.Execute(null);", StringComparison.Ordinal)
            && FixRead("ViewModels/AddBoxViewModel.cs").Contains("LeaveRequested?.Invoke(this, EventArgs.Empty);\n            return;\n        }\n\n        Close();", StringComparison.Ordinal));

        // History: the popover and its row view model were removed when History merged into the Archive (24d97931); its "history/..." checks are retired.

        // ===== PC design-fix round 2 (design audit) =====
        string fx2Overrides = FixRead("Themes/FluentOverrides.axaml");
        Check("pcfix2/buttons: a plain (secondary) button is the surface with a 1 px line in light and dark, one step greyer on hover; Fluent's 1 px border is kept",
            System.Text.RegularExpressions.Regex.Matches(fx2Overrides, "<SolidColorBrush x:Key=\"ButtonBackground\" Color=\"\\{DynamicResource Ab.SurfaceColor\\}\" />").Count == 2
            && System.Text.RegularExpressions.Regex.Matches(fx2Overrides, "<SolidColorBrush x:Key=\"ButtonBorderBrush\" Color=\"\\{DynamicResource Ab.LineColor\\}\" />").Count == 2
            && System.Text.RegularExpressions.Regex.Matches(fx2Overrides, "<SolidColorBrush x:Key=\"ButtonBackgroundPointerOver\" Color=\"\\{DynamicResource Ab.Surface2Color\\}\" />").Count == 2
            && !fx2Overrides.Contains("ButtonBorderThemeThickness", StringComparison.Ordinal));
        static double Fx2Luminance(string hex)
        {
            string h = hex.TrimStart('#');
            h = h.Length == 8 ? h[2..] : h;
            static double Channel(int value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(Convert.ToInt32(h[..2], 16)) + 0.7152 * Channel(Convert.ToInt32(h[2..4], 16)) + 0.0722 * Channel(Convert.ToInt32(h[4..6], 16));
        }

        static double TbContrast(string a, string b)
        {
            double la = Fx2Luminance(a);
            double lb = Fx2Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        var fx2Contrast = new List<string>();
        bool fx2ContrastOk = true;
        foreach (string theme in new[] { "Instrument", "NightDesk", "Paper" })
        {
            string themeXaml = FixRead($"Themes/{theme}.axaml");
            List<string> Colors(string key) => System.Text.RegularExpressions.Regex.Matches(themeXaml, $"<Color x:Key=\"{key}\">(#[0-9A-Fa-f]{{6,8}})</Color>")
                .Select(match => match.Groups[1].Value).ToList();
            List<string> surfaces = Colors("Ab.SurfaceColor");
            List<string> surfaces2 = Colors("Ab.Surface2Color");
            List<string> inks = Colors("Ab.InkColor");
            List<string> drifts = Colors("Ab.DriftColor");
            List<string> accents = Colors("Ab.AccentColor");
            List<string> onAccents = Colors("Ab.OnAccentColor");
            fx2ContrastOk &= surfaces.Count == 2 && surfaces2.Count == 2 && inks.Count == 2 && drifts.Count == 2 && accents.Count == 2 && onAccents.Count == 2;
            for (int mode = 0; fx2ContrastOk && mode < 2; mode++)
            {
                double rest = TbContrast(inks[mode], surfaces[mode]);
                double hover = TbContrast(inks[mode], surfaces2[mode]);
                double danger = TbContrast(drifts[mode], surfaces[mode]);
                double knob = TbContrast(onAccents[mode], accents[mode]);
                fx2Contrast.Add($"{theme}-{(mode == 0 ? "light" : "dark")} text {rest:0.0}/{hover:0.0}, red text {danger:0.0}, switch {knob:0.0}");
                fx2ContrastOk &= rest >= 4.5 && hover >= 4.5 && danger >= 3 && knob >= 3;
            }
        }

        Check("pcfix2/buttons: in all 6 theme x mode combos a secondary button's text reads at 4.5:1 or more at rest and on hover; Delete goal's red text and the switch's knob at 3:1 or more",
            fx2ContrastOk, string.Join("; ", fx2Contrast));
        string fx2Styles = FixRead("Themes/AbStyles.axaml");
        Check("pcfix2/buttons: Delete goal… is the secondary button with red text (Button.dangerText), not the filled red one; switches fill with the accent",
            FixRead("Views/GoalEditorDialog.axaml").Contains("Classes=\"dangerText\" Content=\"Delete goal…\"", StringComparison.Ordinal)
            && fx2Styles.Contains("<Style Selector=\"Button.dangerText /template/ ContentPresenter#PART_ContentPresenter\">\n        <Setter Property=\"Foreground\" Value=\"{DynamicResource Ab.Drift}\" />", StringComparison.Ordinal)
            && fx2Styles.Contains("<Style Selector=\"CheckBox.sw:checked /template/ Border#SwTrack\">\n        <Setter Property=\"Background\" Value=\"{DynamicResource Ab.Accent}\" />", StringComparison.Ordinal));

        // The rail: Stats left it; Goals stays lit on Stats.
        string fx2Main = FixRead("MainWindow.axaml");
        Check("pcfix2/rail: the rail is Today, Tasks, Plan, Goals (no Stats item); the Goals item is lit on Goals and on Stats; MainTab.Stats and its page stay",
            !fx2Main.Contains("RailButton Label=\"Stats\"", StringComparison.Ordinal)
            && fx2Main.Contains("<controls:RailButton Label=\"Goals\" Icon=\"TrackChanges\" IsSelected=\"{Binding IsGoalsRailSelected}\"", StringComparison.Ordinal)
            && FixRead("ViewModels/MainWindowViewModel.cs").Contains("public bool IsGoalsRailSelected => SelectedTab is (int)MainTab.Goals or (int)MainTab.Stats;", StringComparison.Ordinal)
            && Enum.IsDefined(AccountabiliBuddy.App.ViewModels.MainTab.Stats));

        // The Today sidebar: the rail text, the narrow-window rule.
        var fx2State = new AccountabiliBuddy.App.Services.Today.TodaySidebarState();
        bool fx2OpenWide = fx2State.IsOpen;
        fx2State.NarrowChanged(true);
        bool fx2RailNarrow = !fx2State.IsOpen;
        fx2State.Toggle();
        bool fx2PeekNarrow = fx2State.IsOpen;
        fx2State.NarrowChanged(false);
        bool fx2BackWide = fx2State.IsOpen;
        fx2State.NarrowChanged(true);
        fx2State.SessionChanged(true);
        fx2State.SessionChanged(false);
        bool fx2RailAfterSession = !fx2State.IsOpen;
        Check("pcfix2/sidebar: outside a session a narrow window puts the sidebar on its rail (Ctrl+\\ still opens it, not remembered); wide again it is back as left; a session ending in a narrow window lands on the rail",
            fx2OpenWide && fx2RailNarrow && fx2PeekNarrow && fx2BackWide && fx2RailAfterSession);
        Check("pcfix2/sidebar: the rail text reads 'Ctrl+\\ to hide' while the sidebar is open, 'to show' on the rail, 'hidden during session' in a session",
            FixRead("ViewModels/TodaySidebarViewModel.cs").Contains("public string RailNote => _state.IsOpen ? \"Ctrl+\\\\ to hide\" : _state.InSession ? \"hidden during session\" : \"Ctrl+\\\\ to show\";", StringComparison.Ordinal));
        var fx2Prefs = AccountabiliBuddy.App.Services.Today.TodayLayoutPreferences.Default;
        Check("pcfix2/layout: Today's layout defaults: More today off, the sidebar from 1280 px; an unknown width falls back to 1280",
            fx2Prefs is { ShowMoreToday: false, SidebarMinWidth: 1280, ShowFinishedToday: true }
            && AccountabiliBuddy.App.Services.Today.TodayLayoutRules.Sanitized(fx2Prefs with { SidebarMinWidth = 777 }).SidebarMinWidth == 1280
            && AccountabiliBuddy.App.Services.Today.TodayLayoutRules.Sanitized(fx2Prefs with { SidebarMinWidth = 0 }).SidebarMinWidth == 0);
        string fx2SettingsXaml = FixRead("Views/TodaySettingsView.axaml");
        Check("pcfix2/settings: Settings › Today has 'Show More today', 'Show it when the window is at least' and the More group (Starting the day, End of the workday)",
            new[] { "Text=\"Show More today\"", "Text=\"Show it when the window is at least\"", "Classes=\"sGroup\" Text=\"More\"", "Text=\"Starting the day\"", "Text=\"End of the workday\"" }
                .All(text => fx2SettingsXaml.Contains(text, StringComparison.Ordinal)));
        string fx2SettingsVm = FixRead("ViewModels/SettingsViewModel.cs");
        int At(string section) => fx2SettingsVm.IndexOf($"new SettingsRowViewModel(SettingsSection.{section},", StringComparison.Ordinal);
        Check("pcfix2/settings: the Settings list has two groups: Tabs (Today, Tasks, Your day, Goals) then Everywhere (Focus sessions first)",
            At("Today") > 0 && At("Today") < At("Tasks") && At("Tasks") < At("YourDay") && At("YourDay") < At("Goals") && At("Goals") < At("FocusSessions")
            && fx2SettingsVm.Contains("GroupHead = \"Tabs\"", StringComparison.Ordinal) && fx2SettingsVm.Contains("GroupHead = \"Everywhere\"", StringComparison.Ordinal)
            && new AccountabiliBuddy.App.ViewModels.SettingsRowViewModel(AccountabiliBuddy.App.ViewModels.SettingsSection.Today, "Today", Material.Icons.MaterialIconKind.CalendarToday, "x") { GroupHead = "Tabs" }
                is { HasGroupHead: true, RowMargin.Top: 30 });

        // Tasks: the columns shrink before they scroll sideways.
        var fx2Columns = new AccountabiliBuddy.App.Controls.TaskColumnsPanel { MinColumnWidth = 300, Spacing = 14 };
        for (int i = 0; i < 3; i++)
        {
            fx2Columns.Children.Add(new Avalonia.Controls.Border());
        }

        fx2Columns.Measure(new Avalonia.Size(764, 300));
        double fx2Small = fx2Columns.DesiredSize.Width;
        fx2Columns.Measure(new Avalonia.Size(1340, 300));
        double fx2Wide = fx2Columns.DesiredSize.Width;
        fx2Columns.ViewportWidth = 500;
        fx2Columns.Measure(new Avalonia.Size(double.PositiveInfinity, 300));
        double fx2Tiny = fx2Columns.DesiredSize.Width;
        Check("pcfix2/tasks: three bins fit the smallest window's room (764) with no sideways scrolling, share a wide one, and page (never scroll) once they would go under 220",
            fx2Small <= 764 && fx2Small >= 760 && Math.Abs(fx2Wide - 1340) < 3 && Math.Abs(fx2Tiny - 500) < 1, $"{fx2Small}, {fx2Wide}, {fx2Tiny}");
        Check("pcfix2/tasks: the tidy-up card reads '3 tasks untouched for 3+ weeks' ('1 task' for one)",
            new AccountabiliBuddy.Core.Tasks.TidyUpCard(3, 3, DayOfWeek.Monday).Title == "3 tasks untouched for 3+ weeks"
            && new AccountabiliBuddy.Core.Tasks.TidyUpCard(1, 3, DayOfWeek.Monday).Title == "1 task untouched for 3+ weeks");

        // Today's rows before a session: the start's own rule.
        string fx2Service = FixRead("Services/SessionTasksService.cs");
        Check("pcfix2/today: Today's list before a session and the session start use one rule (SessionActions.StartFocus), so the session focuses the rows shown",
            fx2Service.Contains("started = SessionActions.StartFocus(started, planned, AllowanceOf(started));", StringComparison.Ordinal)
            && fx2Service.Contains("return SessionActions.StartFocus(Current with { Tasks = joining }, planned, allowance);", StringComparison.Ordinal)
            && FixRead("ViewModels/TasksViewModel.cs").Contains("SessionChecklist preview = _tasks.StartPreview() ?? current;", StringComparison.Ordinal));

        // Goals: the reminder that rings next.
        DateTime fx2Now = new(2026, 11, 12, 20, 30, 0);
        var fx2Eight = new G.GoalReminder(Guid.NewGuid(), Guid.NewGuid(), G.GoalReminderDays.EveryDay, new TimeOnly(20, 0), 1, DateTimeOffset.UnixEpoch);
        var fx2Late = fx2Eight with { Time = new TimeOnly(21, 30) };
        var fx2Past = fx2Eight with { Days = G.GoalReminderDays.Date, Date = new DateOnly(2026, 11, 1) };
        var fx2Sunday = fx2Eight with { Days = G.GoalReminderDays.Weekdays, Weekdays = [G.GoalWeekday.Sunday], Time = new TimeOnly(18, 0) };
        Check("pcfix2/goals: a reminder's next ring: 8:00 PM every day at 8:30 PM is tomorrow, 9:30 PM is today, a past date never, Sundays the coming Sunday",
            AccountabiliBuddy.App.ViewModels.GoalDetailViewModel.NextRing(fx2Eight, fx2Now) == new DateTime(2026, 11, 13, 20, 0, 0)
            && AccountabiliBuddy.App.ViewModels.GoalDetailViewModel.NextRing(fx2Late, fx2Now) == new DateTime(2026, 11, 12, 21, 30, 0)
            && AccountabiliBuddy.App.ViewModels.GoalDetailViewModel.NextRing(fx2Past, fx2Now) is null
            && AccountabiliBuddy.App.ViewModels.GoalDetailViewModel.NextRing(fx2Sunday, fx2Now) == new DateTime(2026, 11, 15, 18, 0, 0));
        Check("pcfix2/goals: the Reminders card draws a Next badge on the row that rings next; heatmap day labels default to All",
            FixRead("Views/GoalDetailView.axaml").Contains("<Border Grid.Column=\"5\" Classes=\"nextBadge\" IsVisible=\"{Binding IsNext}\"", StringComparison.Ordinal)
            && GS.GoalPageSettings.Default.HeatmapLabels == GS.GoalHeatmapLabels.All);
        string fx2Sidebar = FixRead("Views/TodaySidebarView.axaml");
        Check("pcfix2/sidebar: Today's goals has the Goals › link, a habit's tick circle and an amount goal's Log, each with a name",
            fx2Sidebar.Contains("x:Name=\"GoalsLink\"", StringComparison.Ordinal) && fx2Sidebar.Contains("Classes=\"goalTick\" Classes.hit=\"{Binding IsHit}\" IsVisible=\"{Binding CanTick}\"", StringComparison.Ordinal)
            && fx2Sidebar.Contains("Classes=\"goalLog\" Content=\"Log\" IsVisible=\"{Binding CanLog}\"", StringComparison.Ordinal)
            && new AccountabiliBuddy.App.ViewModels.TodayGoalRowViewModel(Guid.NewGuid(), "Run", Material.Icons.MaterialIconKind.Run, Avalonia.Media.Brushes.Black, "2 / 3", 0.6, false, false, false, CanTick: true)
                is { TickTip: "Mark done today", LogName: "Log Run" });
    }
}
