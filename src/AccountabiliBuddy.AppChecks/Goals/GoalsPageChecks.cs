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

namespace AccountabiliBuddy.AppChecks.Goals;

/// <summary>Round 2 R5a: the Goals PC page (view models over the real goals store and rules; own temp database).</summary>
internal static class GoalsPageChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var store = w.Store;
        var service = w.Service;
        var r5Protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        string r5Dir = DataDirGuard.NewFolder("r5a");
        DateTime r5Local = new(2026, 11, 12, 10, 30, 0);
        var r5Clock = new Clock(new DateTimeOffset(r5Local, TimeZoneInfo.Local.GetUtcOffset(r5Local)));
        var r5Db = new LocalDatabase(r5Dir);
        var r5Docs = new SqliteJsonDocumentStore(r5Db, r5Clock);
        var r5Config = new ConfigurationService(new SqliteProfileStore(r5Db, r5Clock), r5Docs, r5Clock);
        var r5Sessions = new SessionController(new SessionEngine(r5Clock), r5Config, r5Clock);
        var r5Daily = new GoalService(r5Docs);
        r5Daily.LoadBlocking();
        var r5Store = new GS.GoalStore(r5Docs, r5Protector, r5Clock);
        GS.GoalsMigration.RunBlocking(r5Db, r5Store, r5Clock, r5Dir);
        var r5Goals = new GS.GoalsService(r5Store, r5Daily, r5Sessions, r5Clock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        var r5Today = DateOnly.FromDateTime(r5Local);
        DateOnly r5Yesterday = r5Today.AddDays(-1);
        DateTimeOffset R5At(DateOnly day, int hour)
        {
            DateTime local = day.ToDateTime(new TimeOnly(hour, 0));
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var r5Focus = new List<SyncSession>();
        var r5Data = new GS.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [r5Focus], _ => null, _ => false, () => false, r5Store, r5Clock);
        await r5Data.ReloadAsync();
        Guid r5Fitness = Guid.NewGuid();
        await r5Goals.SaveAreaAsync(new G.GoalArea(r5Fitness, "Fitness", "fitness_center", "#E76F51", 1, r5Clock.Now));
        G.GoalSourceRule R5Hand() => new(Guid.NewGuid(), G.GoalSourceType.Hand);
        Guid floss = Guid.NewGuid();
        Guid run = Guid.NewGuid();
        Guid read = Guid.NewGuid();
        await r5Goals.AddGoalAsync(new G.Goal(floss, r5Fitness, "Floss", "self_improvement", "#2A9D8F", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Day, null, G.GoalUnit.YesNo), [R5Hand()], R5At(r5Today.AddDays(-20), 9), 1, r5Clock.Now, ShowOnToday: true));
        await r5Goals.AddGoalAsync(new G.Goal(run, r5Fitness, "Run", "directions_run", "#E9C46A", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Week, 3, G.GoalUnit.YesNo), [R5Hand()], R5At(r5Today.AddDays(-30), 9), 2, r5Clock.Now));
        await r5Goals.AddGoalAsync(new G.Goal(read, r5Fitness, "Read", "menu_book", "#6D597A", G.GoalKind.Habit,
            new G.GoalTarget(G.GoalPeriod.Day, null, G.GoalUnit.YesNo), [R5Hand()], R5At(r5Today.AddDays(-30), 9), 3, r5Clock.Now, ShowOnToday: true));
        await r5Goals.PauseGoalAsync(read);
        // Floss ticked every day from its first day to the day before yesterday: yesterday is missed (behind this week, no streak).
        var r5Ticks = Enumerable.Range(2, 19).Select(back => new G.GoalEntry(Guid.NewGuid(), floss, r5Today.AddDays(-back), null, 1, G.GoalEntrySource.Hand, R5At(r5Today.AddDays(-back), 21))).ToList();
        await r5Store.ChangeAsync(null, (lists, _) => lists with { Entries = [.. lists.Entries, .. r5Ticks] });

        var r5Page = new AccountabiliBuddy.App.ViewModels.GoalsViewModel(r5Goals, r5Data, () => false);
        r5Page.SetShown(true);
        AccountabiliBuddy.App.ViewModels.GoalListViewModel r5List = r5Page.List;
        IEnumerable<Guid> ShownIds() => r5List.ShownRows.Select(row => row.Id);

        // Splitter: limits, the list-shrinks-first rule, collapse, keys, persistence, reset.
        Check("r5a/splitter: a width is kept to 360-560 (NaN is the default 470)",
            AccountabiliBuddy.App.Controls.PaneSplitter.Clamp(300, 360, 560, 470) == 360 && AccountabiliBuddy.App.Controls.PaneSplitter.Clamp(900, 360, 560, 470) == 560
            && AccountabiliBuddy.App.Controls.PaneSplitter.Clamp(double.NaN, 360, 560, 470) == 470 && AccountabiliBuddy.App.Controls.PaneSplitter.Clamp(512, 360, 560, 470) == 512);
        Check("r5a/splitter: with keyboard focus ← and → move it 10 px, other keys not at all",
            AccountabiliBuddy.App.Controls.PaneSplitter.KeyDelta(Avalonia.Input.Key.Left, 10) == -10 && AccountabiliBuddy.App.Controls.PaneSplitter.KeyDelta(Avalonia.Input.Key.Right, 10) == 10
            && AccountabiliBuddy.App.Controls.PaneSplitter.KeyDelta(Avalonia.Input.Key.Up, 10) == 0);
        var wide = AccountabiliBuddy.App.Controls.SplitPanesPanel.Layout(1304, 16, 470, 360, 760, 480, 60);
        var small = AccountabiliBuddy.App.Controls.SplitPanesPanel.Layout(964, 16, 470, 360, 760, 480, 60);
        var tiny = AccountabiliBuddy.App.Controls.SplitPanesPanel.Layout(800, 16, 470, 360, 760, 480, 60);
        var roomy = AccountabiliBuddy.App.Controls.SplitPanesPanel.Layout(2000, 16, 560, 360, 760, 480, 60);
        Check("r5a/splitter: the list keeps its width while the detail has 760; it shrinks first (to 360) in a smaller page; below that it collapses to icons",
            wide == (470, false) && small == (360, false) && tiny == (60, true) && roomy == (560, false), $"{wide} {small} {tiny} {roomy}");
        await r5Page.CommitListWidthAsync(520);
        var r5Restart = new GS.GoalStore(r5Docs, r5Protector, r5Clock);
        r5Restart.LoadBlocking();
        Check("r5a/splitter: a drag's end is remembered in goals.ui and survives a restart", r5Store.Ui.ListWidth == 520 && r5Restart.Ui.ListWidth == 520 && r5Page.ListWidth == 520);
        await r5Page.CommitListWidthAsync(999);
        bool atMax = r5Store.Ui.ListWidth == 560;
        await r5Page.CommitListWidthAsync(100);
        Check("r5a/splitter: what is remembered stays within 360-560", atMax && r5Store.Ui.ListWidth == 360);
        await r5Page.CommitListWidthAsync(GS.GoalUiPreferences.DefaultListWidth);
        Check("r5a/splitter: a double-click (the default) puts 470 back", r5Store.Ui.ListWidth == 470 && r5Page.ListWidth == 470);

        // The view switch: By area / Current / All; paused goals only in All.
        Check("r5a/view: By area (the default) shows active goals in area blocks; a paused goal isn't there, its link is",
            r5List.View == GS.GoalListView.ByArea && ShownIds().Contains(floss) && ShownIds().Contains(run) && !ShownIds().Contains(read)
            && r5List.Blocks.All(block => block.ShowsHeader) && r5List.PausedLinkText == "1 paused goal · show them in All" && r5List.Count == 3,
            string.Join(", ", r5List.Blocks.Select(block => block.Title)) + " | " + r5List.PausedLinkText);
        await r5List.SetViewCommand.ExecuteAsync(GS.GoalListView.Current);
        Check("r5a/view: Current shows active goals only, in one block without a header; no paused link",
            r5List.View == GS.GoalListView.Current && r5List.Blocks.Count == 1 && !r5List.Blocks[0].ShowsHeader && !ShownIds().Contains(read)
            && ShownIds().Count() == 3 && !r5List.HasPausedLink);
        await r5List.SetViewCommand.ExecuteAsync(GS.GoalListView.All);
        Check("r5a/view: All shows every goal in one block, the paused one last, faded, with 'since' and a Paused pill; the count reads all",
            r5List.Blocks.Count == 1 && ShownIds().Last() == read && r5List.Rows[read] is { IsPaused: true, Pill: "Paused" } pausedRow
            && pausedRow.PausedSince == "since " + AccountabiliBuddy.App.Services.Goals.GoalTexts.Date(r5Today, r5Today) && r5List.Count == 4);
        var r5Restart2 = new GS.GoalStore(r5Docs, r5Protector, r5Clock);
        r5Restart2.LoadBlocking();
        Check("r5a/view: the view is remembered (goals.ui) across a restart", r5Restart2.Ui.ListView == GS.GoalListView.All);
        await r5List.ShowAllCommand.ExecuteAsync(null);
        await r5List.SetViewCommand.ExecuteAsync(GS.GoalListView.ByArea);

        // This week: paused goals leave every count.
        int behindBefore = r5List.ThisWeek.Behind;
        Check("r5a/thisweek: the card counts active goals only (Deep work, Floss, Run; the paused Read is left out)",
            r5List.ThisWeek.Total == 3 && r5List.ThisWeek.OnTrack + r5List.ThisWeek.Behind + r5List.ThisWeek.NotDue == 3 && behindBefore >= 1
            && r5Page.Facts.First(facts => facts.Goal.Id == floss).Status == G.GoalPeriodStatus.Behind,
            $"{r5List.ThisWeek.OnTrack} on track, {r5List.ThisWeek.Behind} behind, {r5List.ThisWeek.NotDue} not due, of {r5List.ThisWeek.Total}");

        // Back-fill: tick yesterday from the day panel; the week and the streak follow; untick undoes it.
        r5Page.Select(floss);
        int streakBefore = r5Page.Facts.First(facts => facts.Goal.Id == floss).Streak;
        r5Page.Detail.Heatmap.PickDayCommand.Execute(r5Yesterday);
        AccountabiliBuddy.App.ViewModels.GoalDayPanelViewModel panel = r5Page.Detail.DayPanel;
        bool pickedYesterday = panel.Day == r5Yesterday && panel.IsPast && panel.CanTick && panel.TickText == "Tick it" && panel.Status == "Missed";
        await panel.TickCommand.ExecuteAsync(null);
        GS.GoalFacts? flossAfter = r5Page.Facts.FirstOrDefault(facts => facts.Goal.Id == floss);
        G.GoalEntry? backFill = r5Store.Lists.Entries.LastOrDefault(entry => entry.GoalId == floss && entry.Day == r5Yesterday && entry.IsLive);
        Check("r5a/backfill: a cell picks a past day; Tick it saves a hand entry of 1 on that day (a back-fill)",
            pickedYesterday && backFill is { Source: G.GoalEntrySource.Hand, Value: 1 } && backFill.IsBackFill(TimeZoneInfo.Local), backFill?.ToString() ?? "none");
        Check("r5a/backfill: ticking yesterday updates This week (one fewer behind) and rejoins the streak (20 days)",
            r5List.ThisWeek.Behind == behindBefore - 1 && flossAfter?.Status == G.GoalPeriodStatus.OnTrack && streakBefore == 0 && flossAfter.Streak == 20,
            $"behind {behindBefore} -> {r5List.ThisWeek.Behind}, streak {streakBefore} -> {flossAfter?.Streak}");
        Check("r5a/backfill: the day panel stays on that day after the refresh and offers Untick", panel.Day == r5Yesterday && panel.TickText == "Untick" && panel.Status.StartsWith("Counted", StringComparison.Ordinal));
        await panel.TickCommand.ExecuteAsync(null);
        Check("r5a/backfill: Untick (a hand entry of 0, the one untick encoding) makes the day missed again: behind, no streak",
            r5Store.Lists.Entries.Last(entry => entry.GoalId == floss && entry.Day == r5Yesterday).Value == 0
            && r5List.ThisWeek.Behind == behindBefore && r5Page.Facts.First(facts => facts.Goal.Id == floss).Streak == 0);
        panel.BackToTodayCommand.Execute(null);
        Check("r5a/backfill: Back to today puts the panel on today", panel.Day == r5Today && !panel.IsPast && r5Page.Detail.Heatmap.SelectedDay is null);
        r5Page.Select(G.Goal.DeepWorkId);
        Check("r5a/backfill: Deep work's day panel offers no hand entry (focus only)", !r5Page.Detail.DayPanel.CanTick && !r5Page.Detail.DayPanel.CanEdit);

        // A waiting Deep work lowering on its tile, and Cancel.
        bool weeklySet = await r5Goals.SetDeepWorkWeeklyAsync(600) == GS.GoalChangeResult.Applied;
        bool weeklyWaits = await r5Goals.SetDeepWorkWeeklyAsync(300) == GS.GoalChangeResult.Waiting;
        r5Page.Refresh();
        AccountabiliBuddy.App.ViewModels.GoalTileViewModel? periodTile = r5Page.Detail.Tiles.FirstOrDefault(tile => tile.Kind == "period");
        Check("r5a/pending: a lower weekly target waiting shows on This period: 'Lowers to 5h at <12-hour time>' with Cancel",
            weeklySet && weeklyWaits && periodTile?.Pending is string pendingText && pendingText.StartsWith("Lowers to 5h at ", StringComparison.Ordinal)
            && (pendingText.EndsWith(" AM", StringComparison.Ordinal) || pendingText.EndsWith(" PM", StringComparison.Ordinal)) && periodTile.CancelPendingCommand is not null,
            periodTile?.Pending ?? "none");
        if (periodTile?.CancelPendingCommand is { } cancelWeekly)
        {
            await cancelWeekly.ExecuteAsync(null);
        }

        r5Page.Refresh();
        Check("r5a/pending: Cancel drops the waiting lowering (through GoalsService); the weekly target stays 10h; the line goes",
            r5Goals.DeepWorkSettings is { PendingWeekly: null, WeeklyMinutes: 600 } && r5Page.Detail.Tiles.First(tile => tile.Kind == "period").Pending is null);
        bool dailyWaits = await r5Goals.SetDeepWorkDailyAsync(30) == GS.GoalChangeResult.Waiting;
        r5Page.Refresh();
        AccountabiliBuddy.App.ViewModels.GoalTileViewModel todayTile = r5Page.Detail.Tiles.First(tile => tile.Kind == "today");
        bool dailyShown = todayTile.Pending?.StartsWith("Lowers to 30 min at ", StringComparison.Ordinal) == true;
        if (todayTile.CancelPendingCommand is { } cancelDaily)
        {
            await cancelDaily.ExecuteAsync(null);
        }

        Check("r5a/pending: a lower daily target waits on the Today tile; Cancel keeps the daily goal (60) through GoalService",
            dailyWaits && dailyShown && r5Goals.DeepWorkSettings.PendingDaily is null && r5Daily.Current.DailyMinutes == 60, todayTile.Pending ?? "none");

        // Today's goals on the Today sidebar: the goals with Show on Today, not paused.
        var r5TodayGoals = new AccountabiliBuddy.App.ViewModels.TodayGoalsViewModel(null, r5Goals, r5Data);
        Check("r5a/today: Today's goals lists the goals with Show on Today (Deep work, Floss), never a paused one (Read) or one without it (Run)",
            r5TodayGoals.ShownIds.SequenceEqual([G.Goal.DeepWorkId, floss]), string.Join(", ", r5TodayGoals.Rows.Select(row => row.Name)));
        await r5Page.ToggleShowOnTodayAsync(run);
        await r5Page.ToggleShowOnTodayAsync(floss);
        Check("r5a/today: Show on Today ✓ (the goal menu) adds or removes a goal at once",
            r5TodayGoals.ShownIds.SequenceEqual([G.Goal.DeepWorkId, run]) && r5Page.GoalMenu(run).Any(entry => entry.Header == "Show on Today" && entry.IsChecked),
            string.Join(", ", r5TodayGoals.Rows.Select(row => row.Name)));
        Check("r5a/today: with no goals service the part falls back to the Deep work card (nothing listed, no empty note)",
            new AccountabiliBuddy.App.ViewModels.TodayGoalsViewModel(null, null, null) is { HasRows: false, ShowsEmpty: false });

        // Options and the goal menu.
        bool settingsOpened = false;
        r5Page.OpenGoalsSettings = () => settingsOpened = true;
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> r5Options = r5Page.OptionsMenu();
        r5Options[^1].Command?.Execute(null);
        // PC design-fix round 2 (board Goals-PC › Options): Charts first, then List; the choices sit inline (Segments).
        List<string> r5Heads = r5Options.Where(entry => !entry.IsSeparator).Select(entry => entry.Header).ToList();
        Check("r5a/options: Options holds Charts (Week starts on, Heatmap day labels, Month lines, Extra tiles) then List (Group by, Sort, Areas); its last row, Goals settings ›, opens Settings › Goals (hook)",
            r5Options[^1] is { Header: "Goals settings", OpensMore: true } && settingsOpened
            && r5Heads.SequenceEqual(new[] { "Charts", "Week starts on", "Heatmap day labels", "Month lines", "Extra tiles", "List", "Group by", "Sort", "Areas", "Goals settings" })
            && r5Options.All(entry => entry.Shortcut is null), string.Join(", ", r5Heads));
        Check("pcfix2/options: Week starts on (Mon, Sun, Sat), Heatmap day labels (All, Some, None), Group by (Area, None) and Sort (Your order, Behind first) are inline segments with one in force",
            new[] { ("Week starts on", "Mon|Sun|Sat"), ("Heatmap day labels", "All|Some|None"), ("Group by", "Area|None"), ("Sort", "Your order|Behind first") }
                .All(pair => r5Options.First(entry => entry.Header == pair.Item1) is { Segments: { } segments, Children: null }
                    && string.Join("|", segments.Select(segment => segment.Header)) == pair.Item2 && segments.Count(segment => segment.IsChecked) == 1));
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry behindFirst = r5Options.First(entry => entry.Header == "Sort").Segments!.First(entry => entry.Header == "Behind first");
        if (behindFirst.Command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand behindAsync)
        {
            await behindAsync.ExecuteAsync(null);
        }

        Check("pcfix2/options: Sort › Behind first is stored (goals.ui) and comes back as the segment in force",
            r5Store.Ui.Sort == GS.GoalListSort.BehindFirst
            && r5Page.OptionsMenu().First(entry => entry.Header == "Sort").Segments!.First(entry => entry.IsChecked).Header == "Behind first");
        List<bool> behindFlags = r5Page.List.ShownRows.Select(row => r5Page.Facts.First(facts => facts.Goal.Id == row.Id).Status == G.GoalPeriodStatus.Behind).ToList();
        Check("pcfix2/options: with Behind first no goal that is behind sits under one that is not, inside its group",
            r5Page.List.Blocks.All(block => block.Rows.Select(row => r5Page.Facts.First(facts => facts.Goal.Id == row.Id).Status == G.GoalPeriodStatus.Behind)
                .SkipWhile(behind => behind).All(behind => !behind)), string.Join(",", behindFlags));
        await r5Store.SetUiAsync(r5Store.Ui with { Sort = GS.GoalListSort.YourOrder });
        // HM1: Month lines (Darker, Normal, Lighter, Off): one device-local choice for every heatmap.
        string hmRepo = RepoPaths.Root + "";
        Check("hm1/default: month lines are Normal until chosen", GS.GoalPageSettings.Default.MonthLines == GS.GoalMonthLines.Normal && r5Store.PageSettings.MonthLines == GS.GoalMonthLines.Normal);
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry hmLines = r5Page.OptionsMenu().First(entry => entry.Header == "Month lines");
        Check("hm1/menu: Goals Options > Charts has Month lines (Darker, Normal, Lighter, Off) inline, Normal in force, right after Heatmap day labels",
            hmLines is { Segments: { } hmSegments, Children: null } && string.Join("|", hmSegments.Select(segment => segment.Header)) == "Darker|Normal|Lighter|Off"
            && hmSegments.Single(segment => segment.IsChecked).Header == "Normal"
            && r5Page.OptionsMenu().Select(entry => entry.Header).SkipWhile(header => header != "Heatmap day labels").Skip(1).First() == "Month lines");
        Check("hm1/menu: Stats Options has the same row",
            AccountabiliBuddy.App.ViewModels.PageOptionsMenus.Stats(GS.GoalMonthLines.Lighter, _ => Task.CompletedTask) is { } hmStats
            && hmStats.First(entry => entry.Header == "Month lines").Segments!.Single(segment => segment.IsChecked).Header == "Lighter"
            && string.Join("|", hmStats.First(entry => entry.Header == "Month lines").Segments!.Select(segment => segment.Header)) == "Darker|Normal|Lighter|Off");
        foreach (GS.GoalMonthLines hmValue in new[] { GS.GoalMonthLines.Darker, GS.GoalMonthLines.Lighter, GS.GoalMonthLines.Off, GS.GoalMonthLines.Normal })
        {
            AccountabiliBuddy.App.ViewModels.TaskMenuEntry hmSegment = r5Page.OptionsMenu().First(entry => entry.Header == "Month lines").Segments!.First(segment => segment.Header == hmValue.ToString());
            if (hmSegment.Command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand hmAsync)
            {
                await hmAsync.ExecuteAsync(null);
            }

            r5Page.Refresh();
            var hmSettings = new AccountabiliBuddy.App.ViewModels.GoalsSettingsViewModel(r5Goals);
            var hmHistory = new AccountabiliBuddy.App.ViewModels.StatsGoalHistoryViewModel(r5Page.Facts[0], r5Data.Current, r5Store.PageSettings, null);
            Check($"hm1/{hmValue}: stored, one change reaches goal detail, Stats goal history and Settings > Goals, and the Options row shows it",
                r5Store.PageSettings.MonthLines == hmValue && r5Page.Detail.Heatmap.MonthLines == hmValue && hmHistory.Heatmap.MonthLines == hmValue
                && hmSettings.MonthLinesIndex == hmSettings.MonthLineChoices.ToList().IndexOf(hmValue.ToString())
                && r5Page.OptionsMenu().First(entry => entry.Header == "Month lines").Segments!.Single(segment => segment.IsChecked).Header == hmValue.ToString());
        }

        var hmSettingsVm = new AccountabiliBuddy.App.ViewModels.GoalsSettingsViewModel(r5Goals);
        hmSettingsVm.MonthLinesIndex = 3;
        await hmSettingsVm.SaveAsync();
        r5Page.Refresh();
        Check("hm1/settings: Settings > Goals > Month lines = Off is saved and reaches the goal detail heatmap", r5Store.PageSettings.MonthLines == GS.GoalMonthLines.Off && r5Page.Detail.Heatmap.MonthLines == GS.GoalMonthLines.Off);
        hmSettingsVm.MonthLinesIndex = 1;
        await hmSettingsVm.SaveAsync();
        string hmJson = System.Text.Json.JsonSerializer.Serialize(r5Store.PageSettings with { MonthLines = GS.GoalMonthLines.Lighter });
        Check("hm1/store: the choice is a plain string in goals.settings; a document without it reads as Normal; an unknown value clamps",
            hmJson.Contains("\"MonthLines\":\"Lighter\"", StringComparison.Ordinal)
            && System.Text.Json.JsonSerializer.Deserialize<GS.GoalPageSettings>("{\"WeekStart\":\"Sunday\",\"HeatmapLabels\":\"All\",\"ExtraTiles\":null}")!.Clamped().MonthLines == GS.GoalMonthLines.Normal
            && (GS.GoalPageSettings.Default with { MonthLines = (GS.GoalMonthLines)99 }).Clamped().MonthLines == GS.GoalMonthLines.Normal);
        Check("hm1/store: month lines sit in goals.settings, which is already a device setting in backups (not synced)",
            File.ReadAllText(Path.Combine(hmRepo, "src/AccountabiliBuddy.App/Services/Backup/DeviceSettingsRegistry.cs")).Contains("\"goals.settings\"", StringComparison.Ordinal));
        string hmStyles = File.ReadAllText(Path.Combine(hmRepo, "src/AccountabiliBuddy.App/Themes/AbStyles.axaml")).Replace("\r\n", "\n");
        string hmControl = File.ReadAllText(Path.Combine(hmRepo, "src/AccountabiliBuddy.App/Controls/HeatmapControl.cs"));
        Check("hm1/tokens: the line strengths are the theme tokens (Normal Ab.Faint, Lighter Ab.Line, Darker Ab.Muted); the control holds no colour literal",
            hmStyles.Contains("HeatmapControl\">\n        <Setter Property=\"DividerBrush\" Value=\"{DynamicResource Ab.Faint}\"", StringComparison.Ordinal)
            && hmStyles.Contains("HeatmapControl:monthLinesLighter\">\n        <Setter Property=\"DividerBrush\" Value=\"{DynamicResource Ab.Line}\"", StringComparison.Ordinal)
            && hmStyles.Contains("HeatmapControl:monthLinesDarker\">\n        <Setter Property=\"DividerBrush\" Value=\"{DynamicResource Ab.Muted}\"", StringComparison.Ordinal)
            && !hmControl.Contains("Color.Parse", StringComparison.Ordinal) && !hmControl.Contains("Color.FromRgb", StringComparison.Ordinal) && !hmControl.Contains("Colors.", StringComparison.Ordinal));
        // Off keeps the labels and the spacing: the dividers are drawn only, never measured.
        var hmControlOff = new AccountabiliBuddy.App.Controls.HeatmapControl { ColumnCount = 20, RowCount = 7, FixedCellSize = 15, CellGap = 3, MonthLines = GS.GoalMonthLines.Off, Dividers = [new(5, 3)], ColumnSpans = [new("Jan", 2)] };
        var hmControlOn = new AccountabiliBuddy.App.Controls.HeatmapControl { ColumnCount = 20, RowCount = 7, FixedCellSize = 15, CellGap = 3, MonthLines = GS.GoalMonthLines.Normal, Dividers = [new(5, 3)], ColumnSpans = [new("Jan", 2)] };
        hmControlOff.Measure(new Avalonia.Size(900, 300));
        hmControlOn.Measure(new Avalonia.Size(900, 300));
        Check("hm1/off: Off measures exactly like Normal (labels and spacing unchanged)", hmControlOff.DesiredSize == hmControlOn.DesiredSize && hmControlOn.DesiredSize.Width > 0, hmControlOn.DesiredSize.ToString());
        System.Reflection.MethodInfo hmDividers = typeof(AccountabiliBuddy.App.ViewModels.StatsViewModel).Assembly.GetType("AccountabiliBuddy.App.ViewModels.StatsHeatPanels")!.GetMethod("MonthDividers")!;
        // Monday Jan 1 2024 start, 10 weeks: Feb 1 is a Thursday (offset 31: column 4, row 3), Mar 1 a Friday (offset 60: column 8, row 4).
        var hmLinesFound = (IReadOnlyList<AccountabiliBuddy.App.Controls.HeatmapDivider>)hmDividers.Invoke(null, [new DateOnly(2024, 1, 1), 10, new DateOnly(2024, 3, 10)])!;
        Check("hm1/stats: the Stats year grid gets a month line per month start after the first column",
            hmLinesFound.SequenceEqual([new AccountabiliBuddy.App.Controls.HeatmapDivider(4, 3), new AccountabiliBuddy.App.Controls.HeatmapDivider(8, 4)]), string.Join(",", hmLinesFound));
        Check("hm1/stats: no line after the last day shown",
            ((IReadOnlyList<AccountabiliBuddy.App.Controls.HeatmapDivider>)hmDividers.Invoke(null, [new DateOnly(2024, 1, 1), 10, new DateOnly(2024, 2, 20)])!).Count == 1);

        // The area chips row (boards Goals-PC, Goals-PC-Small; Q395 reversed).
        var r5Chips = r5Page.List.AreaChips.ToList();
        Check("pcfix2/chips: the area chips start with All (picked), then one chip per area that has a goal",
            r5Chips.Count >= 2 && r5Chips[0] is { Text: "All", IsSelected: true, AreaId: null } && r5Chips.Skip(1).All(chip => chip.AreaId is not null && !chip.IsSelected),
            string.Join(", ", r5Chips.Select(chip => chip.Text)));
        Guid chipArea = r5Chips[1].AreaId!.Value;
        r5Chips[1].PickCommand.Execute(null);
        Check("pcfix2/chips: picking an area shows only its goals and marks its chip; All brings every goal back",
            r5Page.List.AreaFilter == chipArea && r5Page.List.AreaChips.Single(chip => chip.IsSelected).AreaId == chipArea
            && r5Page.List.ShownRows.Count > 0
            && r5Page.List.ShownRows.All(row => r5Page.Facts.First(facts => facts.Goal.Id == row.Id).Goal.AreaId == chipArea));
        r5Page.List.AreaChips[0].PickCommand.Execute(null);
        Check("pcfix2/chips: All is picked again and nothing is stored for the pick (this visit only)", r5Page.List.AreaFilter is null && r5Page.List.AreaChips[0].IsSelected);
        AccountabiliBuddy.App.ViewModels.TaskMenuEntry monday = r5Options.First(entry => entry.Header == "Week starts on").Segments!.First(entry => entry.Header == "Mon");
        if (monday.Command is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand mondayAsync)
        {
            await mondayAsync.ExecuteAsync(null);
        }

        Check("r5a/options: Week starts on › Mon is stored (goals.settings) and the week follows it",
            r5Store.PageSettings.WeekStart == G.GoalWeekStart.Monday && r5Page.Facts.First().PeriodSpan.Start.DayOfWeek == DayOfWeek.Monday);
        IReadOnlyList<AccountabiliBuddy.App.ViewModels.TaskMenuEntry> flossMenu = r5Page.GoalMenu(floss);
        Check("r5a/menu: the goal menu starts with the goal's name and shows no key letters (R5b1: values are settings, never keys)",
            flossMenu.Count > 0 && flossMenu[0] is { Header: "Floss", IsHeading: true } && flossMenu.All(entry => entry.Shortcut is null)
            && flossMenu.All(entry => entry.Value is null or not ("F2" or "Del" or "H")));

        // The heatmap fits its width: crop the oldest weeks, step the range down past a month of cropping.
        r5Page.Select(floss);
        AccountabiliBuddy.App.ViewModels.GoalHeatmapViewModel heat = r5Page.Detail.Heatmap;
        heat.SetAvailableWidth(1100);
        heat.SetRangeCommand.Execute(G.GoalHeatmapRange.Year);
        bool yearFits = heat.Range == G.GoalHeatmapRange.Year && heat.CroppedWeeks == 0 && heat.Title == "Last year";
        heat.SetAvailableWidth(600);
        bool steppedToSix = heat.Range == G.GoalHeatmapRange.SixMonths && heat.WantedRange == G.GoalHeatmapRange.Year && heat.CroppedWeeks <= G.GoalHeatmapFit.MaxCroppedColumns;
        heat.SetAvailableWidth(300);
        bool steppedToThree = heat.Range == G.GoalHeatmapRange.ThreeMonths && heat.Title == "Last 3 months";
        Check("r5a/heatmap: a wide slot shows the Year; narrower, the range steps down (6 months, then 3) once more than a month would be cropped",
            yearFits && steppedToSix && steppedToThree, $"{heat.Range} {heat.CroppedWeeks} {heat.Title}");
        heat.PreviousCommand.Execute(null);
        bool pagedBack = heat.CanGoNext && !heat.Title.StartsWith("Last", StringComparison.Ordinal) && heat.Dates is null;
        heat.NextCommand.Execute(null);
        Check("r5a/heatmap: ‹ pages back by the span (the title becomes the dates, › comes on); › returns to the latest page and turns off",
            pagedBack && !heat.CanGoNext && heat.Title.StartsWith("Last", StringComparison.Ordinal));
        Check("r5a/heatmap: today is marked, month dividers and labels are there, no cell is past today",
            heat.Today == r5Today && heat.Dividers.Count >= 1 && heat.MonthLabels.Count >= 2
            && heat.Cells.Where(cell => cell.Date is not null).All(cell => cell.Date <= r5Today)
            && heat.Cells.Any(cell => cell.Date == r5Today && cell.Mark is AccountabiliBuddy.App.Controls.HeatCellMark.Today or AccountabiliBuddy.App.Controls.HeatCellMark.None));
        Check("r5a/heatmap: the hover bubble reads 'Wed 11/11 · 0 min · missed' style (date · value · status)",
            heat.Cells.First(cell => cell.Date == r5Yesterday).Tip == $"{AccountabiliBuddy.App.Services.Goals.GoalTexts.Date(r5Yesterday, r5Today)} · 0 min · missed",
            heat.Cells.First(cell => cell.Date == r5Yesterday).Tip);

        // Private text never in a log: the page writes none (goal names only reach the screen).
        Check("r5a/private: the goal names aren't in any log file of the data folder",
            Directory.GetFiles(r5Dir, "*.log", SearchOption.AllDirectories).All(file => !File.ReadAllText(file).Contains("Floss", StringComparison.Ordinal)));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(r5Dir, true); } catch (IOException) { }
    }
}
