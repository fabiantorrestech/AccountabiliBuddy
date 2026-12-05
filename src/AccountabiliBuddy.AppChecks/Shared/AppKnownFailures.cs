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
        ["shell-styles-and-page-menus/r1b/icons: the sliders (tune) icon means Options only (ADR 32): the page header and the Stats Options button"] =
            "NEEDS AN OWNER DECISION: ADR 32 says the sliders (tune) icon means Options only; the Tasks redesign also uses it in TasksView.axaml (556a8582) and NotebookView.axaml (24d97931)",
        ["shell-title-bar-and-back-forward/tbfix2/session: the footprint is only what the state needs (the Start pill or Ended button alone; in a session the ring, time, ⋯ and the compact extras), and in a session it only grows"] =
            "INTENT CHANGED: the session control is a cemented slot now (owner 2026-11-27, 81bb1e5e): it always takes its whole slot, whose width depends on the window only, whatever the state shows, so there is no per-state footprint and nothing grows in a session; hard-rules › UI rule 7 still records the 2026-11-14 exception this check tests. Owner to retire or restate (e.g. \"the control takes its whole cemented slot in every state\") and update hard-rules",
        ["shell-title-bar-and-back-forward/tbfix2/session: a session start or end eases the footprint over 200 ms (ease-out); with Animations Off it changes at once and the left group fades in"] =
            "INTENT CHANGED: with the cemented slot (owner 2026-11-27, 81bb1e5e) a session start or end no longer changes the control's width, so there is no footprint to ease and the left group no longer fades in (EasedFootprint, FootprintSnapped and FadeInTitleBarStart are gone); hard-rules › UI rule 7 still describes the 200 ms ease. Owner to retire or restate, and update hard-rules",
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
