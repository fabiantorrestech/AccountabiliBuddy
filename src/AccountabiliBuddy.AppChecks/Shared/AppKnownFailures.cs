namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// App checks that fail and are reported as KNOWN, never as a pass, until someone decides what they mean. Key: "area/check name".
/// None of these is a confirmed product bug: STALE ones are source-text or layout expectations written against an App that was redesigned
/// since (the reason names the commit) and need rewriting; UNTRIAGED and NEEDS AN OWNER DECISION ones need a person's look first.
/// </summary>
internal static class AppKnownFailures
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["labels-device-only-screens/lb1b/pc: group by tag: no column for a hidden tag; a task with only hidden tags is under No tag"] =
            "STALE, not yet updated: the PC has no Group by Tag any more (Group by Bins, Labels, None since 46481841, Tasks redesign 4c); the check needs a rewrite for what hidden tags do now",
        ["labels-device-only-screens/lb1bfix/pc: scan: App code reads the raw label list only through the visible API or the allow-list"] =
            "UNTRIAGED (needs a look, it guards what a hidden device-only label can show): four reads of the raw label list are new since the scan's allow-list was written (SessionTasksService.TaskStore.cs:39 and :70, NotebookViewModel.Search.cs:166, LabelGroupSetupService.cs:107); they look like id lookups or later filtered, not leaks",
        ["shell-styles-and-page-menus/r1b/icons: the sliders (tune) icon means Options only (ADR 32): the page header and the Stats Options button"] =
            "NEEDS AN OWNER DECISION: ADR 32 says the sliders (tune) icon means Options only; the Tasks redesign also uses it in TasksView.axaml (556a8582) and NotebookView.axaml (24d97931)",
        ["shell-title-bar-and-back-forward/tbfix/buttons: back / forward are the first thing in the title bar's left group, before the app name, then one 1 px line (none to their left)"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix/buttons: tooltips Back · Alt+Left arrow / Forward, accessible names, Material ChevronLeft / ChevronRight (NAV2), bound to the commands (greyed when there's nowhere to go), never giving way"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/nav2/keys: the column header moves with Ctrl+Alt+Left / Right (step -1 / +1), its tooltips and the grip's say so, and the old Alt-only text is gone"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/nav2/buttons: ChevronLeft / ChevronRight at the same size in the same 28 x 32 slot, tooltips show the keys"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/nav2/slide: every history move raises HistoryNavigating (buttons, mouse keys and Alt+arrows go through Go; the swipe too); the tab's own fade is skipped while the slide puts the place back; tab clicks keep it"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/nav2/swipe: the window listens to horizontal wheel events (bubble, handled too: a vertical scroller marks them handled), asks the scroll guard and the dialog / prompt / popover blockers, never navigates on a vertical wheel"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix/session: the session control sits in the right group just before the synced devices, one 1 px line between them; no centring left"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix2/session: the footprint is only what the state needs (the Start pill or Ended button alone; in a session the ring, time, ⋯ and the compact extras), and in a session it only grows"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix2/session: a session start or end eases the footprint over 200 ms (ease-out); with Animations Off it changes at once and the left group fades in"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix2/session: the footprint never gets narrower than what the control shows (the open extras never spill over the noise control)"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix/layout: narrower, the sound name gives way first (to a short name), then the app name, last the rest of the sound name; back / forward keep their size"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["shell-title-bar-and-back-forward/tbfix2/layout: an app name squeezed below 44 is left out (no lone \"…\") and its room goes back to the sound name"] =
            "STALE, not yet updated: the title bar was rebuilt after these source-text and layout checks (c5e2a2a1 title-bar menu, 81bb1e5e Start session, player and menu fixed at the right, 5bbd9b2e); the expected XAML text and widths need rewriting against the new bar",
        ["today-rows-add-box-and-history/todayfix/line: a plain task reads '● <label> · 25 min', with its time also at the right"] =
            "STALE, not yet updated: every task row now shows its place number left of the check box (1956687a, a341ae3a) and rows were rebuilt (373dbf16); the expected line text needs the new shape",
        ["today-rows-add-box-and-history/todayfix/line: no label = '25 min' alone; no time = '● <label>' alone; neither = no line at all"] =
            "STALE, not yet updated: every task row now shows its place number left of the check box (1956687a, a341ae3a) and rows were rebuilt (373dbf16); the expected line text needs the new shape",
        ["today-rows-add-box-and-history/todayfix/line: a Reminders due today row keeps its label and reads its reminder as the last part"] =
            "STALE, not yet updated: every task row now shows its place number left of the check box (1956687a, a341ae3a) and rows were rebuilt (373dbf16); the expected line text needs the new shape",
        ["today-rows-add-box-and-history/todayfix/view: Today marks its list 'todayRows'; there the row draws the indented line (parent, dot, label, tail, flags) and hides the Tasks page's lines and the label slot"] =
            "STALE, not yet updated: every task row now shows its place number left of the check box (1956687a, a341ae3a) and rows were rebuilt (373dbf16); the expected line text needs the new shape",
        ["today-rows-add-box-and-history/addbox/collapse: at rest the pill is always 160 wide (empty or a draft), full width only while in use: nothing else moves"] =
            "STALE, not yet updated: the add box was rebuilt in Tasks redesign item 5 (0cc0495b); the expected source text needs rewriting",
        ["tasks-shelf-columns-page/pg1/panel: the last page holds what is left (column 9 alone) at the same width as the others"] =
            "STALE, not yet updated: the Shelf's columns and page turning were rebuilt (b0ff30e3 columns, 44c5d205 item 8b page turning); the expected panel, key and XAML text needs rewriting",
        ["tasks-shelf-columns-page/pg1/keys: Tab out of the last column of a page goes to the next page's first column (Shift+Tab to the one before)"] =
            "STALE, not yet updated: the Shelf's columns and page turning were rebuilt (b0ff30e3 columns, 44c5d205 item 8b page turning); the expected panel, key and XAML text needs rewriting",
        ["tasks-shelf-columns-page/pg1/xaml: the page bar sits under the columns, shows only when there is more than one page, with previous / next, a dot per page and a count"] =
            "STALE, not yet updated: the Shelf's columns and page turning were rebuilt (b0ff30e3 columns, 44c5d205 item 8b page turning); the expected panel, key and XAML text needs rewriting",
    };
}
