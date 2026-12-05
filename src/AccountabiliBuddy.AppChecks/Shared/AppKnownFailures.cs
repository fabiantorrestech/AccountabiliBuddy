namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>
/// App checks that fail and are reported as KNOWN, never as a pass, until someone decides what they mean. Key: "area/check name".
/// None of these is a confirmed product bug: INTENT CHANGED ones test a behaviour the App replaced on purpose (the reason names the
/// commit) and need the owner to retire or restate them; NEEDS AN OWNER DECISION ones need a person's look first.
/// </summary>
internal static class AppKnownFailures
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["shell-styles-and-page-menus/r1b/icons: the sliders (tune) icon means Options only (ADR 32): the page header and the Stats Options button"] =
            "NEEDS AN OWNER DECISION: ADR 32 says the sliders (tune) icon means Options only; the Tasks redesign also uses it in TasksView.axaml (556a8582) and NotebookView.axaml (24d97931)",
        ["shell-title-bar-and-back-forward/tbfix2/session: the footprint is only what the state needs (the Start pill or Ended button alone; in a session the ring, time, ⋯ and the compact extras), and in a session it only grows"] =
            "INTENT CHANGED: the session control is a cemented slot now (owner 2026-11-27, 81bb1e5e): it always takes its whole slot, whose width depends on the window only, whatever the state shows, so there is no per-state footprint and nothing grows in a session; hard-rules › UI rule 7 now records the cemented slot and that it replaced the 2026-11-14 exception this check tests (tbfix2/docs checks it). Owner to retire or restate (e.g. \"the control takes its whole cemented slot in every state\")",
        ["shell-title-bar-and-back-forward/tbfix2/session: a session start or end eases the footprint over 200 ms (ease-out); with Animations Off it changes at once and the left group fades in"] =
            "INTENT CHANGED: with the cemented slot (owner 2026-11-27, 81bb1e5e) a session start or end no longer changes the control's width, so there is no footprint to ease and the left group no longer fades in (EasedFootprint, FootprintSnapped and FadeInTitleBarStart are gone); hard-rules › UI rule 7 now records the cemented slot in place of the 200 ms ease. Owner to retire or restate",
    };
}
