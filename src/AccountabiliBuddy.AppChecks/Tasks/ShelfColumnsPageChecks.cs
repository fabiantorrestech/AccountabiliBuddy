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

/// <summary>PG1 (owner 2026-11-14, Q537): the Shelf's columns page instead of scrolling sideways.</summary>
internal static class ShelfColumnsPageChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var wait = w.Wait;
        string pgApp = RepoPaths.Root + "/src/AccountabiliBuddy.App";
        string PgRead(string relative) => File.ReadAllText(Path.Combine(pgApp, relative)).Replace("\r\n", "\n");
        const double Min = 300, Smallest = 220, Gap = 14;
        int PerPage(double room, int count) => TaskColumnPaging.ColumnsPerPage(room, count, Min, Smallest, Gap);

        // Columns per page at the Tasks card's room: 1440 -> 1303, 1100 -> 962, 901 -> 763 (the window less the rail and the margins).
        Check("pg1/fit: 7 columns (6 labels + No label) show 4 per page at 1440, 3 at 1100, 2 at 901",
            PerPage(1303, 7) == 4 && PerPage(962, 7) == 3 && PerPage(763, 7) == 2, $"{PerPage(1303, 7)}, {PerPage(962, 7)}, {PerPage(763, 7)}");
        Check("pg1/fit: 9 columns (8 tags + No tag) show 4 per page at 1440, 3 at 1100, 2 at 901",
            PerPage(1303, 9) == 4 && PerPage(962, 9) == 3 && PerPage(763, 9) == 2);
        Check("pg1/fit: the three bins show together at 1440, 1100 and 901 (shrinking to 220 at 901), as before",
            PerPage(1303, 3) == 3 && PerPage(962, 3) == 3 && PerPage(763, 3) == 3 && TaskColumnPaging.ColumnWidth(763, 3, Gap) >= Smallest);
        Check("pg1/fit: when even three bins would be under 220 they page too (room 650 shows 2, 400 shows 1)", PerPage(650, 3) == 2 && PerPage(400, 3) == 1);
        Check("pg1/fit: more than three columns never shrink below 300 (4 columns at 901 page; at 1303 all four fit)", PerPage(763, 4) == 2 && PerPage(1303, 4) == 4 && PerPage(1000, 4) == 3);
        Check("pg1/fit: columns share the room evenly and a paged column is at least 300 wide whenever 300 fits",
            new[] { 1303.0, 962.0, 763.0, 640.0, 330.0 }.All(room => TaskColumnPaging.ColumnWidth(room, PerPage(room, 9), Gap) >= Min)
            && TaskColumnPaging.ColumnWidth(1303, 4, Gap) == Math.Floor((1303 - 3 * Gap) / 4.0));
        Check("pg1/fit: one column (Group by None) takes the whole width; no columns never divide by zero", PerPage(763, 1) == 1 && PerPage(763, 0) == 1 && TaskColumnPaging.ColumnWidth(763, 1, Gap) == 763);

        // Page numbers.
        Check("pg1/pages: 7 columns are 2 pages of 4, 4 pages of 2; 9 are 3 of 4, 5 of 2; 3 fitting are 1 page",
            TaskColumnPaging.PageCount(7, 4) == 2 && TaskColumnPaging.PageCount(7, 2) == 4 && TaskColumnPaging.PageCount(9, 4) == 3 && TaskColumnPaging.PageCount(9, 2) == 5
            && TaskColumnPaging.PageCount(3, 3) == 1 && TaskColumnPaging.PageCount(0, 3) == 1);
        Check("pg1/pages: the page holding a column and a page's first column", TaskColumnPaging.PageOf(5, 7, 4) == 1 && TaskColumnPaging.PageOf(5, 7, 2) == 2
            && TaskColumnPaging.FirstOfPage(1, 7, 4) == 4 && TaskColumnPaging.FirstOfPage(9, 7, 4) == 4 && TaskColumnPaging.FirstOfPage(-1, 7, 4) == 0);
        Check("pg1/pages: dots up to 7 pages, '2 / 9' beyond", !TaskColumnPaging.UsesCount(7) && TaskColumnPaging.UsesCount(8));

        // The real panel: as many whole columns as fit, none past the room, no sideways extent, hidden columns neither measured nor shown.
        (int Shown, double Right, double MinWidth, double Desired) Lay(double room, int count, int first)
        {
            var panel = new AccountabiliBuddy.App.Controls.TaskColumnsPanel { MinColumnWidth = Min, SmallestColumnWidth = Smallest, Spacing = Gap, FirstIndex = first };
            for (int i = 0; i < count; i++)
            {
                panel.Children.Add(new Avalonia.Controls.Border());
            }

            panel.Measure(new Avalonia.Size(room, 400));
            panel.Arrange(new Avalonia.Rect(0, 0, room, 400));
            var shown = panel.Children.Where(child => child.IsVisible).ToList();
            return (shown.Count, shown.Max(child => child.Bounds.Right), shown.Min(child => child.Bounds.Width), panel.DesiredSize.Width);
        }

        foreach ((double room, int expected) in new[] { (1303.0, 4), (962.0, 3), (763.0, 2) })
        {
            var laid = Lay(room, 9, 0);
            Check($"pg1/panel: 9 columns at {room} show {expected} whole columns, none past the room, each at least 300, the panel exactly the room (no sideways extent)",
                laid.Shown == expected && laid.Right <= room + 0.01 && laid.MinWidth >= Min && Math.Abs(laid.Desired - room) < 0.01, $"{laid.Shown}, {laid.Right}, {laid.MinWidth}, {laid.Desired}");
        }

        var bins763 = Lay(763, 3, 0);
        Check("pg1/panel: the three bins at 901 (room 763) all show, no wider than the room, none under 220", bins763.Shown == 3 && bins763.Right <= 763.01 && bins763.MinWidth >= Smallest);
        // Nine columns are Group by Labels (Tasks redesign 4c: no Group by Tag on the PC), whose pages hold up to 4 columns (MaxPerPage, b0ff30e3);
        // a part-filled last page keeps the full pages' column width (0.1.154).
        (int Shown, double Width, double FullWidth) LayLabels(double room, int count, int first)
        {
            var panel = new AccountabiliBuddy.App.Controls.TaskColumnsPanel
            {
                MinColumnWidth = Min, SmallestColumnWidth = Smallest, Spacing = Gap, MaxPerPage = AccountabiliBuddy.App.ViewModels.ShelfViewModel.MostLabelColumns, FirstIndex = first,
            };
            for (int i = 0; i < count; i++)
            {
                panel.Children.Add(new Avalonia.Controls.Border());
            }

            panel.Measure(new Avalonia.Size(room, 400));
            panel.Arrange(new Avalonia.Rect(0, 0, room, 400));
            var shown = panel.Children.Where(child => child.IsVisible).ToList();
            return (shown.Count, shown.Min(child => child.Bounds.Width), panel.ColumnWidth);
        }

        var firstLabelPage = LayLabels(1303, 9, 0);
        var lastPage = LayLabels(1303, 9, 8);
        Check("pg1/panel: the last page holds what is left (column 9 alone) at the same width as the others",
            firstLabelPage.Shown == 4 && lastPage.Shown == 1 && Math.Abs(lastPage.Width - firstLabelPage.Width) < 0.01
            && Math.Abs(lastPage.Width - TaskColumnPaging.ColumnWidth(1303, 4, Gap)) < 0.01 && Math.Abs(lastPage.FullWidth - lastPage.Width) < 0.01
            && PgRead("Views/ShelfView.axaml").Contains("MaxPerPage=\"{Binding ColumnsPerPageLimit}\"", StringComparison.Ordinal),
            $"{firstLabelPage} / {lastPage}");
        var viewport = new AccountabiliBuddy.App.Controls.TaskColumnsPanel { MinColumnWidth = Min, Spacing = Gap, ViewportWidth = 500 };
        for (int i = 0; i < 5; i++)
        {
            viewport.Children.Add(new Avalonia.Controls.Border());
        }

        viewport.Measure(new Avalonia.Size(double.PositiveInfinity, 300));
        Check("pg1/panel: even offered unlimited room the panel keeps to its viewport (500): no wider extent, 1 column per page", Math.Abs(viewport.DesiredSize.Width - 500) < 0.01 && viewport.ColumnsPerPage == 1);

        // Resize: the column the page was turned to stays in view.
        bool Stays(int anchor, double roomTo)
        {
            var panel = new AccountabiliBuddy.App.Controls.TaskColumnsPanel { MinColumnWidth = Min, SmallestColumnWidth = Smallest, Spacing = Gap, FirstIndex = anchor };
            for (int i = 0; i < 9; i++)
            {
                panel.Children.Add(new Avalonia.Controls.Border());
            }

            panel.Measure(new Avalonia.Size(roomTo, 400));
            return anchor >= panel.ShownFirst && anchor < panel.ShownFirst + panel.ColumnsPerPage;
        }

        Check("pg1/resize: the column the page was turned to stays in view whatever the room becomes (anchors 0-8 at 1303 / 962 / 763 / 640)",
            Enumerable.Range(0, 9).All(anchor => new[] { 1303.0, 962.0, 763.0, 640.0 }.All(to => Stays(anchor, to))));
        var pagerResize = new AccountabiliBuddy.App.ViewModels.ColumnPagerViewModel();
        pagerResize.Use("label", Enumerable.Range(0, 9).Select(i => "c" + i).ToList());
        pagerResize.SetPerPage(4);
        pagerResize.GoToPage(1);
        int before = pagerResize.FirstIndex;
        pagerResize.SetPerPage(2);
        int pagesAtTwo = pagerResize.PageCount;
        pagerResize.SetPerPage(3);
        pagerResize.SetPerPage(4);
        Check("pg1/resize: resizing never moves the page's anchor (nothing jumps); the page count recomputes (9 columns: 5 pages at 2, 3 at 4)",
            pagerResize.FirstIndex == before && before == 4 && pagesAtTwo == 5 && pagerResize.PageCount == 3 && pagerResize.PageIndex == 1);

        // The page bar's state: remembered per grouping for the session; never stored.
        var pager = new AccountabiliBuddy.App.ViewModels.ColumnPagerViewModel();
        var labelKeys = Enumerable.Range(0, 7).Select(i => "label:" + i).ToList();
        var tagKeys = Enumerable.Range(0, 9).Select(i => "tag:" + i).ToList();
        pager.Use("label", labelKeys);
        pager.SetPerPage(2);
        Check("pg1/bar: 7 columns at 2 per page: 4 pages, page 1 of 4, previous disabled, next enabled, four dots",
            pager.PageCount == 4 && pager.PageIndex == 0 && pager.HasPages && pager.ShowDots && !pager.ShowCount && pager.Dots.Count == 4 && pager.Dots[0].IsCurrent
            && !pager.PreviousCommand.CanExecute(null) && pager.NextCommand.CanExecute(null) && pager.CountText == "1 / 4");
        pager.NextCommand.Execute(null);
        pager.NextCommand.Execute(null);
        Check("pg1/bar: Next twice shows page 3 (columns 4 and 5), the third dot is current", pager.PageIndex == 2 && pager.FirstIndex == 4 && pager.Dots[2].IsCurrent && pager.KeysOnPage.SequenceEqual(["label:4", "label:5"]));
        pager.Dots[0].Command.Execute(null);
        Check("pg1/bar: a dot jumps to its page", pager.PageIndex == 0);
        pager.GoToPage(2);
        pager.Use("tag", tagKeys);
        Check("pg1/remember: another grouping (Tag) starts at its own page (the first), not Label's", pager.FirstIndex == 0 && pager.PageIndex == 0);
        pager.GoToPage(1);
        pager.Use("label", labelKeys);
        Check("pg1/remember: back in Label the page you left (3) is back", pager.PageIndex == 2 && pager.FirstIndex == 4);
        pager.Use("tag", tagKeys);
        Check("pg1/remember: and Tag is still on its page 2", pager.PageIndex == 1 && pager.FirstIndex == 2);
        pager.Use("label", labelKeys.Take(3).ToList());
        Check("pg1/remember: fewer columns than the remembered page clamp inside the pages (3 columns at 2 per page: page 2 of 2)", pager.FirstIndex == 2 && pager.PageIndex == 1 && pager.PageCount == 2);
        Check("pg1/remember: a page is never stored: it lives in the view model only, not in the layout document",
            !PgRead("ViewModels/ColumnPagerViewModel.cs").Contains("_layout", StringComparison.Ordinal) && !PgRead("ViewModels/ColumnPagerViewModel.cs").Contains("Store", StringComparison.Ordinal)
            && !PgRead("Services/Tasks/TaskLayoutPreferences.cs").Contains("Page", StringComparison.Ordinal));
        pager.Use("label", labelKeys);
        pager.SetPerPage(1);
        Check("pg1/bar: 7 pages still show dots (the remembered page 3 reads '3 / 7')", pager.PageCount == 7 && pager.ShowDots && !pager.ShowCount && pager.CountText == "3 / 7");
        pager.Use("label", labelKeys.Concat(["label:7"]).ToList());
        Check("pg1/bar: 8 pages show the count in place of dots", pager.PageCount == 8 && pager.ShowCount && !pager.ShowDots && pager.Dots.Count == 0 && pager.CountText == "3 / 8");
        var fitAll = new AccountabiliBuddy.App.ViewModels.ColumnPagerViewModel();
        fitAll.Use("bins", ["bin:sort", "bin:next", "bin:later"]);
        fitAll.SetPerPage(3);
        Check("pg1/bar: three bins that fit have no bar (one page, as today)", !fitAll.HasPages && fitAll.PageCount == 1);

        // A column moved across a page edge takes its page along.
        var moved = new AccountabiliBuddy.App.ViewModels.ColumnPagerViewModel();
        var seven = Enumerable.Range(0, 7).Select(i => "k" + i).ToList();
        moved.Use("label", seven);
        moved.SetPerPage(4);
        IReadOnlyList<string>? afterEdge = TaskColumnOrder.MovedBy(seven, null, "k3", 1);
        moved.Reveal("k3");
        moved.Use("label", afterEdge!.ToList());
        Check("pg1/move: Ctrl+Alt+→ on the last column of page 1 puts it first on page 2, and the bar turns to page 2",
            afterEdge![4] == "k3" && moved.PageIndex == 1 && moved.KeysOnPage[0] == "k3");
        IReadOnlyList<string>? backEdge = TaskColumnOrder.MovedBy(afterEdge, null, "k3", -1);
        moved.Reveal("k3");
        moved.Use("label", backEdge!.ToList());
        Check("pg1/move: Ctrl+Alt+← on the first column of page 2 sends it back to the end of page 1 and the bar turns back", moved.PageIndex == 0 && moved.KeysOnPage[3] == "k3");
        moved.GoToPage(1);
        moved.Use("label", seven);
        Check("pg1/move: a rebuild with nothing asked for leaves the page alone (a reveal is used once)", moved.PageIndex == 1);
        string columnsCode = PgRead("ViewModels/TasksViewModel.Columns.cs");
        Check("pg1/move: the reveal is asked for only when the order really changed, by the keys and by the grip drag alike; the page rebuild reports the columns to the bar",
            columnsCode.Contains("if (order is null)\n        {\n            return Task.CompletedTask;\n        }\n\n        // PG1: a column moved across a page edge takes its page with it (the next rebuild turns to the page that holds it).\n        Shelf.Pager.Reveal(key);", StringComparison.Ordinal)
            && columnsCode.Contains("return StoreColumnOrder(key, stored => TaskColumnOrder.MovedOnto(", StringComparison.Ordinal)
            && PgRead("ViewModels/TasksViewModel.cs").Contains("Shelf.Pager.Use(grouping ?? \"none\", sections.Select(section => section.Key).ToList());", StringComparison.Ordinal));

        // A drag held over the bar's buttons turns the page after 600 ms and keeps turning while held.
        var drag = new AccountabiliBuddy.App.ViewModels.ColumnPagerViewModel();
        drag.Use("label", Enumerable.Range(0, 9).Select(i => "d" + i).ToList());
        drag.SetPerPage(2);
        var nextButton = new Avalonia.Controls.Button { Command = drag.NextCommand };
        AccountabiliBuddy.App.Controls.PageTurnHover.SetStep(nextButton, 1);
        var prevButton = new Avalonia.Controls.Button { Command = drag.PreviousCommand };
        AccountabiliBuddy.App.Controls.PageTurnHover.SetStep(prevButton, -1);
        var other = new Avalonia.Controls.Button();
        var ticks = new List<(TimeSpan Every, Action Tick, bool[] Stopped)>();
        var realSchedule = AccountabiliBuddy.App.Controls.PageTurnHover.Schedule;
        AccountabiliBuddy.App.Controls.PageTurnHover.Schedule = (every, tick) =>
        {
            var stopped = new[] { false };
            ticks.Add((every, tick, stopped));
            return new ActionDisposable(() => stopped[0] = true);
        };
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(nextButton);
        bool waiting = ticks.Count == 1 && ticks[0].Every == TimeSpan.FromMilliseconds(600) && drag.PageIndex == 0 && nextButton.Classes.Contains("dragHot");
        ticks[0].Tick();
        Check("pg1/drag: holding a drag on the page bar's next button starts a 600 ms wait (the button lights), then turns the page", waiting && drag.PageIndex == 1);
        ticks[0].Tick();
        Check("pg1/drag: still held, it turns again at the next 600 ms (so a drag reaches any column)", drag.PageIndex == 2);
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(nextButton);
        Check("pg1/drag: moving within the same button does not restart the wait", ticks.Count == 1);
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(other);
        Check("pg1/drag: leaving the button cancels the wait (nothing turns later, the light goes out)", ticks[0].Stopped[0] && !nextButton.Classes.Contains("dragHot") && AccountabiliBuddy.App.Controls.PageTurnHover.Hot is null);
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(prevButton);
        ticks[1].Tick();
        Check("pg1/drag: the previous button turns back a page", ticks.Count == 2 && drag.PageIndex == 1);
        AccountabiliBuddy.App.Controls.PageTurnHover.Cancel();
        Check("pg1/drag: the drag ending cancels the wait", ticks[1].Stopped[0] && AccountabiliBuddy.App.Controls.PageTurnHover.Hot is null);
        drag.GoToPage(4);
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(nextButton);
        Check("pg1/drag: at the last page the next button is disabled and a drag over it starts nothing", ticks.Count == 2 && AccountabiliBuddy.App.Controls.PageTurnHover.Hot is null);
        drag.GoToPage(3);
        AccountabiliBuddy.App.Controls.PageTurnHover.Update(nextButton);
        ticks[2].Tick();
        ticks[2].Tick();
        Check("pg1/drag: held to the end it stops at the last page by itself", drag.PageIndex == 4 && ticks[2].Stopped[0] && AccountabiliBuddy.App.Controls.PageTurnHover.Hot is null);
        AccountabiliBuddy.App.Controls.PageTurnHover.Schedule = realSchedule;
        string sectionCode = PgRead("Views/TaskSectionView.axaml.cs");
        string columnCode = PgRead("Views/TaskColumnView.axaml.cs");
        Check("pg1/drag: a task drag (the row's handle) and a column drag (the grip) both report what is under the pointer and cancel when they end",
            sectionCode.Contains("Controls.PageTurnHover.Update(hit);", StringComparison.Ordinal) && sectionCode.Contains("internal void EndDrag()\n    {\n        Controls.PageTurnHover.Cancel();", StringComparison.Ordinal)
            && columnCode.Contains("Controls.PageTurnHover.Update(hit);", StringComparison.Ordinal) && columnCode.Contains("private void EndGripDrag()\n    {\n        Controls.PageTurnHover.Cancel();", StringComparison.Ordinal));

        // Keys.
        string shelfXaml = PgRead("Views/ShelfView.axaml");
        string shelfCode = PgRead("Views/ShelfView.axaml.cs");
        string tasksCode = PgRead("Views/TasksView.axaml.cs");
        Check("pg1/keys: Ctrl+PageUp / Ctrl+PageDown turn the page on the Tasks page and are named in the buttons' tips; the keyboard follows into the columns",
            tasksCode.Contains("e.KeyModifiers == KeyModifiers.Control && e.Key is Key.PageUp or Key.PageDown", StringComparison.Ordinal)
            && tasksCode.Contains("shelf.TurnPage(e.Key == Key.PageDown ? 1 : -1, shelf.KeyboardIsInColumns());", StringComparison.Ordinal)
            && shelfXaml.Contains("Previous page (Ctrl+PageUp)", StringComparison.Ordinal) && shelfXaml.Contains("Next page (Ctrl+PageDown)", StringComparison.Ordinal));
        var pageKeyUsers = Directory.EnumerateFiles(pgApp, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains("\\obj\\", StringComparison.Ordinal) && !path.Contains("\\bin\\", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("Key.PageUp", StringComparison.Ordinal) || File.ReadAllText(path).Contains("Key.PageDown", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)!).Order().ToList();
        // #39: the label colour wheel (HsvWheel) moves brightness with Page Up / Page Down only while it has focus, inside the colour
        // flyout of Settings > Tasks > Labels (a popup, never the Tasks page), so it never meets the page turn.
        Check("pg1/keys: nothing else on the Tasks page uses Page Up / Page Down (the noise popover's volume keys, the hotkey box and the label colour wheel's flyout are elsewhere)",
            pageKeyUsers.SequenceEqual(["HotkeyBox.cs", "HsvWheel.cs", "NoiseVolumeKeys.cs", "TasksView.axaml.cs"]), string.Join(", ", pageKeyUsers));
        Check("pg1/keys: Tab out of the last column of a page goes to the next page's first column (Shift+Tab to the one before)",
            shelfCode.Contains("AddHandler(KeyDownEvent, OnTabKeyDown, RoutingStrategies.Tunnel);", StringComparison.Ordinal)
            && shelfCode.Contains("focus.FindNextElement(forward ? NavigationDirection.Next : NavigationDirection.Previous)", StringComparison.Ordinal)
            && shelfCode.Contains("string? key = (delta > 0 ? _subscribed.Pager.KeysOnPage.FirstOrDefault() : _subscribed.Pager.KeysOnPage.LastOrDefault());", StringComparison.Ordinal)
            && shelfCode.Contains("if (TurnPage(forward ? 1 : -1, keepKeyboard: true))", StringComparison.Ordinal)
            // 4c: the keyboard lands on the column's own header (a label column's in Group by Labels) once the new page is laid out.
            && shelfCode.Contains("FocusColumnLater(key);", StringComparison.Ordinal) && shelfCode.Contains("view?.FocusHeader();", StringComparison.Ordinal)
            && columnCode.Contains("Button header = DataContext is TaskSectionViewModel { IsLabelColumn: true } ? LabelHeaderButton : HeaderButton;\n        header.Focus(NavigationMethod.Directional);", StringComparison.Ordinal));

        // Layout and look.
        Check("pg1/xaml: the columns no longer sit in a scroller: no sideways scroll bar anywhere in the Shelf; the panel gets the page and reports the width",
            !shelfXaml.Contains("ColumnsScroller", StringComparison.Ordinal) && !shelfXaml.Contains("HorizontalScrollBarVisibility=\"Auto\"", StringComparison.Ordinal)
            && shelfXaml.Contains("ScrollViewer.HorizontalScrollBarVisibility=\"Disabled\" ScrollViewer.VerticalScrollBarVisibility=\"Disabled\"", StringComparison.Ordinal)
            && shelfXaml.Contains("FirstIndex=\"{Binding Pager.FirstIndex}\" ColumnsPerPage=\"{Binding Pager.PerPage, Mode=OneWayToSource}\"", StringComparison.Ordinal));
        // b0ff30e3 / 44c5d205: the columns are row 1 under Group by Labels' band row, the bar row 2; Group by Labels turns its pages from the
        // band row's own ‹ › instead (so the bottom bar shows for the other groupings only).
        int pageBarAt = shelfXaml.IndexOf("<StackPanel x:Name=\"PageBar\"", StringComparison.Ordinal);
        int pageBarEnd = pageBarAt > 0 ? shelfXaml.IndexOf("</StackPanel>\n    </Grid>", pageBarAt, StringComparison.Ordinal) : -1;
        string pageBar = pageBarAt > 0 && pageBarEnd > pageBarAt ? shelfXaml[pageBarAt..pageBarEnd] : string.Empty;
        string shelfColumnsVm = PgRead("ViewModels/ShelfViewModel.Columns.cs");
        Check("pg1/xaml: the page bar sits under the columns, shows only when there is more than one page, with previous / next, a dot per page and a count",
            shelfXaml.Contains("<Grid RowDefinitions=\"Auto,*,Auto\">", StringComparison.Ordinal) && shelfXaml.Contains("<ItemsControl x:Name=\"Columns\"", StringComparison.Ordinal)
            && shelfXaml.IndexOf("<Panel Grid.Row=\"1\">", StringComparison.Ordinal) is int columnsRow && columnsRow > 0 && columnsRow < shelfXaml.IndexOf("<ItemsControl x:Name=\"Columns\"", StringComparison.Ordinal)
            && pageBar.StartsWith("<StackPanel x:Name=\"PageBar\" Grid.Row=\"2\"", StringComparison.Ordinal) && pageBar.Contains("IsVisible=\"{Binding ShowsBottomPager}\"", StringComparison.Ordinal)
            && shelfColumnsVm.Contains("public bool ShowsBottomPager => !IsGroupedByLabels && Pager.HasPages;", StringComparison.Ordinal)
            && pageBar.Contains("Kind=\"ChevronLeft\"", StringComparison.Ordinal) && pageBar.Contains("Kind=\"ChevronRight\"", StringComparison.Ordinal)
            && pageBar.Contains("IsVisible=\"{Binding Pager.ShowDots}\"", StringComparison.Ordinal) && pageBar.Contains("IsVisible=\"{Binding Pager.ShowCount}\"", StringComparison.Ordinal)
            && pageBar.Contains("controls:PageTurnHover.Step=\"-1\"", StringComparison.Ordinal) && pageBar.Contains("controls:PageTurnHover.Step=\"1\"", StringComparison.Ordinal)
            // Group by Labels' own page turn: previous / next labels with the same keys and drag hold.
            && shelfXaml.Contains("x:Name=\"PreviousLabelsButton\" Classes=\"labelPager\" Command=\"{Binding Pager.PreviousCommand}\" controls:PageTurnHover.Step=\"-1\"", StringComparison.Ordinal)
            && shelfXaml.Contains("x:Name=\"NextLabelsButton\" Classes=\"labelPager\" Command=\"{Binding Pager.NextCommand}\" controls:PageTurnHover.Step=\"1\"", StringComparison.Ordinal)
            && shelfXaml.Contains("<Grid x:Name=\"BandRow\" ColumnDefinitions=\"*,Auto\" ColumnSpacing=\"14\" Margin=\"0,0,0,8\" IsVisible=\"{Binding IsGroupedByLabels}\">", StringComparison.Ordinal),
            pageBar.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Check("pg1/xaml: the bar uses theme tokens only (no literal colours)",
            !System.Text.RegularExpressions.Regex.IsMatch(shelfXaml, "#[0-9A-Fa-f]{6,8}\\b|Foreground=\"(Black|White|Gray)\"") && shelfXaml.Contains("Ab.Ink", StringComparison.Ordinal) && shelfXaml.Contains("Ab.Faint", StringComparison.Ordinal));
        string panelCode = PgRead("Controls/TaskColumnsPanel.cs");
        Check("pg1/motion: a page turn slides and fades the columns at the Animations speed (Off: none, no transform touched)",
            panelCode.Contains("if (Motion.Current is not { IsOn: true } motion)\n        {\n            return;\n        }", StringComparison.Ordinal) && panelCode.Contains("TimeSpan duration = motion.Scale(SlideTime);", StringComparison.Ordinal)
            && panelCode.Contains("if (from != to)", StringComparison.Ordinal));
        string hardRulesPg = File.ReadAllText(RepoPaths.Root + "/doc/hard-rules.md").Replace("\r\n", "\n");
        Check("pg1/docs: hard-rules' Tasks layout says the columns page (never scroll sideways), the page bar, Ctrl+PageUp / Ctrl+PageDown and the per-grouping session memory",
            hardRulesPg.Contains("never scroll sideways", StringComparison.Ordinal) && hardRulesPg.Contains("Ctrl+PageUp", StringComparison.Ordinal) && hardRulesPg.Contains("page bar", StringComparison.Ordinal));
        Check("pg1/swipe: the Back / Forward swipe stays off over the paged columns (the guard names the panel while it is paged); the Shelf adds no wheel or swipe handler",
            PgRead("Services/Navigation/HorizontalScrollGuard.cs").Contains("visual is Controls.TaskColumnsPanel { ColumnsPerPage: var perPage } columns && perPage < columns.Children.Count", StringComparison.Ordinal)
            && !shelfCode.Contains("PointerWheelChanged", StringComparison.Ordinal) && !shelfXaml.Contains("PointerWheelChanged", StringComparison.Ordinal));
    }
}
