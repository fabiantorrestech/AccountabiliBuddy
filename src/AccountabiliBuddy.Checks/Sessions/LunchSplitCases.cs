using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// LU1a parity tables, area "lu1a" (split lunch and discard, ADR 88): the day's lunch rule (ops.json), what a device takes from a file (receive.json),
/// structural equality (equality.json), the delivery line's comparison (delivery.json), the per-mode discard setting (setting.json) and the lunch's
/// sync JSON (wire.json). The cases and their expected answers are written here by hand, once: the C# checks (LunchSplitChecks) assert the Core rule against
/// them and the same files are read by the Kotlin checks (Lu1aCases) against the phone's twin, so neither side's expected values come from its own
/// rule. Times are minutes after 2026-11-13 00:00 UTC (local time = UTC in the checks).
/// </summary>
internal static class LunchSplitCases
{
    private const string Area = "lu1a";
    private static readonly DateTimeOffset Day = new(2026, 11, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>A lunch in minutes: start, end, edit stamp, allowance, counted pieces (null = unknown, an older app), discarded.</summary>
    public sealed record Spec(int Start, int End, int? Edited = null, int? Allowance = null, (int Start, int End)[]? Counted = null, bool Discarded = false, long EndTicks = 0);

    /// <summary>One answer: a lunch (null = none), minutes, or a flag; <see cref="Kind"/> says which one counts.</summary>
    public sealed record Exp(string Kind, Spec? Lunch = null, int? Minutes = null, bool? Flag = null)
    {
        public static Exp OfLunch(Spec? lunch) => new("lunch", Lunch: lunch);

        public static Exp OfMinutes(int minutes) => new("minutes", Minutes: minutes);

        public static Exp OfFlag(bool flag) => new("flag", Flag: flag);
    }

    public sealed record Op(string Name, string Verb, int Now, Spec? Lunch, int Number, bool Allowed, int Fallback, Exp Expected, long NumberTicks = 0);

    public sealed record Receive(string Name, int Now, Spec? Ours, Spec Received, Spec? Expected);

    public sealed record Equality(string Name, Spec A, Spec B, bool Equal);

    public sealed record Delivery(string Name, int Now, Spec Ours, Spec Theirs, bool Has);

    public sealed record Setting(string Name, bool Allowed, bool? Pending, int? PendingFrom, bool Wanted, int Now, int Wait, bool Session, string Outcome, bool ExpAllowed, bool? ExpPending, int? ExpPendingFrom);

    public sealed record Ready(string Name, bool Allowed, bool? Pending, int? PendingFrom, int Now, bool Session, bool ExpAllowed, bool? ExpPending);

    public static int H(int hours, int minutes = 0) => hours * 60 + minutes;

    static Spec S(int start, int end, int? edited = null, int? allowance = null, (int, int)[]? counted = null, bool discarded = false, long endTicks = 0) => new(start, end, edited, allowance, counted, discarded, endTicks);

    const long HalfMinute = TimeSpan.TicksPerMinute / 2;

    static readonly (int, int)[] None = [];

    // Verbs: begin (Number = length in minutes), count, startAgain (Fallback), discard (Allowed), adjust (Number = change in minutes, Fallback), held,
    // remaining (Fallback), canStart (Fallback), canDiscard (Allowed), autoStart.
    public static readonly Op[] Ops =
    [
        new("begin: 60 minutes at noon is the day's allowance", "begin", H(12), null, 60, true, 60, Exp.OfLunch(S(H(12), H(13), H(12), 60, None))),
        new("begin: a length over 120 is held to 120", "begin", H(12), null, 150, true, 60, Exp.OfLunch(S(H(12), H(14), H(12), 120, None))),
        new("begin: a length of 0 is held to a minute", "begin", H(12), null, 0, true, 60, Exp.OfLunch(S(H(12), H(12, 1), H(12), 1, None))),

        new("count: 20 of 60 counted, the piece ends now", "count", H(12, 20), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(12, 20), H(12, 20), 60, None))),
        new("count: nothing runs, nothing to count", "count", H(13, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(null)),
        new("count: a discarded lunch has nothing to count", "count", H(12, 10), S(H(12), H(12), H(12, 5), 60, None, true), 0, true, 60, Exp.OfLunch(null)),

        new("remaining: 20 of 60 counted leaves 40", "remaining", H(12, 25), S(H(12), H(12, 20), H(12, 20), 60, None), 0, true, 30, Exp.OfMinutes(40)),
        new("remaining: the same 40 whatever this device's own length setting is (90)", "remaining", H(12, 25), S(H(12), H(12, 20), H(12, 20), 60, None), 0, true, 90, Exp.OfMinutes(40)),
        new("remaining: a running piece counts up to now", "remaining", H(12, 30), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfMinutes(30)),
        new("remaining: two pieces, 20 and 20 used", "remaining", H(13, 45), S(H(13, 20), H(13, 40), H(13, 40), 60, [(H(12), H(12, 20))]), 0, true, 60, Exp.OfMinutes(20)),
        new("remaining: an older app's record has no allowance, this device's length stands in (60)", "remaining", H(12, 25), S(H(12), H(12, 20), H(12, 20)), 0, true, 60, Exp.OfMinutes(40)),
        new("remaining: an older app's record, this device's length 30", "remaining", H(12, 25), S(H(12), H(12, 20), H(12, 20)), 0, true, 30, Exp.OfMinutes(10)),
        new("remaining: a discarded piece used nothing, the full allowance is back", "remaining", H(12, 30), S(H(12), H(12), H(12, 5), 60, None, true), 0, true, 60, Exp.OfMinutes(60)),

        new("startAgain: End = now + the 40 left, the counted piece moves into the list", "startAgain", H(13), S(H(12), H(12, 20), H(12, 20), 60, None), 0, true, 60, Exp.OfLunch(S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]))),
        new("startAgain: a second start again, the counted list grows", "startAgain", H(13, 30), S(H(13), H(13, 20), H(13, 20), 60, [(H(12), H(12, 20))]), 0, true, 60, Exp.OfLunch(S(H(13, 30), H(13, 50), H(13, 30), 60, [(H(12), H(12, 20)), (H(13), H(13, 20))]))),
        new("startAgain: a piece is running, nothing starts", "startAgain", H(12, 30), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(null)),
        new("startAgain: nothing left, nothing starts", "startAgain", H(14), S(H(12), H(13), H(13), 60, None), 0, true, 60, Exp.OfLunch(null)),
        new("startAgain: exactly one minute left starts", "startAgain", H(14), S(H(12), H(12, 59), H(12, 59), 60, None), 0, true, 60, Exp.OfLunch(S(H(14), H(14, 1), H(14), 60, [(H(12), H(12, 59))]))),
        new("startAgain: after a discard the full allowance is back and nothing is counted", "startAgain", H(12, 40), S(H(12), H(12), H(12, 30), 60, None, true), 0, true, 60, Exp.OfLunch(S(H(12, 40), H(13, 40), H(12, 40), 60, None))),
        new("startAgain: an older app's record, this device's length (60) gives the allowance", "startAgain", H(13), S(H(12), H(12, 20), H(12, 20)), 0, true, 60, Exp.OfLunch(S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]))),

        new("discard: the only piece, early", "discard", H(12, 5), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(12), H(12, 5), 60, None, true))),
        new("discard: any time in the piece, 50 minutes in", "discard", H(12, 50), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(12), H(12, 50), 60, None, true))),
        new("discard: the setting is off for this mode, refused", "discard", H(12, 5), S(H(12), H(13), H(12), 60, None), 0, false, 60, Exp.OfLunch(null)),
        new("discard: nothing runs, refused", "discard", H(13, 10), S(H(12), H(13), H(13), 60, None), 0, true, 60, Exp.OfLunch(null)),
        new("discard: a later piece goes back to the last counted one", "discard", H(13, 10), S(H(13), H(13, 50), H(13), 60, [(H(12), H(12, 20))]), 0, true, 60, Exp.OfLunch(S(H(12), H(12, 20), H(13, 10), 60, None))),

        new("adjust: +5 moves the end and the allowance", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), 5, true, 60, Exp.OfLunch(S(H(12), H(13, 5), H(12, 10), 65, None))),
        new("adjust: -5 moves the end and the allowance", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), -5, true, 60, Exp.OfLunch(S(H(12), H(12, 55), H(12, 10), 55, None))),
        new("adjust: +5 at 120 minutes in total changes nothing", "adjust", H(12, 10), S(H(12), H(14), H(12), 120, None), 5, true, 60, Exp.OfLunch(null)),
        new("adjust: +5 up to the day's 120 with 60 counted", "adjust", H(13, 40), S(H(13), H(13, 55), H(13), 115, [(H(11), H(12))]), 5, true, 60, Exp.OfLunch(S(H(13), H(14), H(13, 40), 120, [(H(11), H(12))]))),
        new("adjust: +5 past the day's 120 with 60 counted changes nothing", "adjust", H(13, 40), S(H(13), H(14), H(13), 120, [(H(11), H(12))]), 5, true, 60, Exp.OfLunch(null)),
        new("adjust: -5 never ends sooner than a minute from now", "adjust", H(12, 57), S(H(12), H(13), H(12), 60, None), -5, true, 60, Exp.OfLunch(S(H(12), H(12, 58), H(12, 57), 58, None))),
        new("adjust: -5 never makes it longer", "adjust", H(12, 59), S(H(12), H(13), H(12), 60, None), -5, true, 60, Exp.OfLunch(null)),
        new("adjust rounding: +30 s is a half minute, rounded away from zero to +1 (allowance 61)", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(13), H(12, 10), 61, None, false, HalfMinute)), HalfMinute),
        new("adjust rounding: -30 s is a half minute, rounded away from zero to -1 (allowance 59)", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(12, 59), H(12, 10), 59, None, false, HalfMinute)), -HalfMinute),
        new("adjust rounding: just under a half minute (1 tick) rounds to 0", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(13), H(12, 10), 60, None, false, HalfMinute - 1)), HalfMinute - 1),
        new("adjust rounding: just over a half minute (1 tick) rounds to 1", "adjust", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfLunch(S(H(12), H(13), H(12, 10), 61, None, false, HalfMinute + 1)), HalfMinute + 1),
        new("begin rounding: a length 1 tick over 60 minutes has an allowance of 61 (rounded up to the tick, not the millisecond)", "begin", H(12), null, 60, true, 60, Exp.OfLunch(S(H(12), H(13), H(12), 61, None, false, 1)), 1),
        new("adjust: nothing runs, nothing changes", "adjust", H(13, 10), S(H(12), H(13), H(13), 60, None), 5, true, 60, Exp.OfLunch(null)),
        new("adjust: an older app's record gets this device's length as the allowance, then moves it", "adjust", H(12, 10), S(H(12), H(13), H(12)), 5, true, 60, Exp.OfLunch(S(H(12), H(13, 5), H(12, 10), 65))),

        new("held: the day's total is held to 120 (100 counted leaves 20)", "held", H(15), S(H(15), H(16, 40), H(15), 120, [(H(12), H(13, 40))]), 0, true, 60, Exp.OfLunch(S(H(15), H(15, 20), H(15), 120, [(H(12), H(13, 40))]))),
        new("held: a discarded piece is zero length, so it can never read as running", "held", H(12), S(H(12), H(13), H(12), 60, None, true), 0, true, 60, Exp.OfLunch(S(H(12), H(12), H(12), 60, None, true))),
        new("held: a discarded piece already zero length stays", "held", H(12), S(H(12), H(12), H(12), 60, None, true), 0, true, 60, Exp.OfLunch(S(H(12), H(12), H(12), 60, None, true))),
        new("held: an allowance past 120 is held to 120", "held", H(12), S(H(12), H(13), H(12), 200, None), 0, true, 60, Exp.OfLunch(S(H(12), H(13), H(12), 120, None))),

        new("canStart: no lunch yet", "canStart", H(12), null, 0, true, 60, Exp.OfFlag(true)),
        new("canStart: a piece runs", "canStart", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfFlag(false)),
        new("canStart: ended with 40 left", "canStart", H(12, 30), S(H(12), H(12, 20), H(12, 20), 60, None), 0, true, 60, Exp.OfFlag(true)),
        new("canStart: ended with nothing left", "canStart", H(13, 30), S(H(12), H(13), H(13), 60, None), 0, true, 60, Exp.OfFlag(false)),
        new("canStart: after a discard", "canStart", H(12, 30), S(H(12), H(12), H(12, 5), 60, None, true), 0, true, 60, Exp.OfFlag(true)),

        new("canDiscard: a piece runs and the mode allows it", "canDiscard", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, true, 60, Exp.OfFlag(true)),
        new("canDiscard: a piece runs and the mode turned it off", "canDiscard", H(12, 10), S(H(12), H(13), H(12), 60, None), 0, false, 60, Exp.OfFlag(false)),
        new("canDiscard: nothing runs", "canDiscard", H(13, 10), S(H(12), H(13), H(13), 60, None), 0, true, 60, Exp.OfFlag(false)),
        new("canDiscard: no lunch", "canDiscard", H(12, 10), null, 0, true, 60, Exp.OfFlag(false)),

        new("autoStart: a day with no lunch record starts a fixed lunch by itself", "autoStart", H(12), null, 0, true, 60, Exp.OfFlag(true)),
        new("autoStart: a discarded lunch is still a record, a fixed lunch never starts again by itself", "autoStart", H(12, 10), S(H(12), H(12), H(12, 5), 60, None, true), 0, true, 60, Exp.OfFlag(false)),
        new("autoStart: a counted lunch is a record", "autoStart", H(12, 30), S(H(12), H(12, 20), H(12, 20), 60, None), 0, true, 60, Exp.OfFlag(false)),
    ];

    public static readonly Receive[] Receives =
    [
        new("a first lunch is taken", H(12, 5), null, S(H(12), H(13), H(12), 60, None), S(H(12), H(13), H(12), 60, None)),
        new("a newer edit wins", H(12, 25), S(H(12), H(13), H(12), 60, None), S(H(12), H(12, 20), H(12, 20), 60, None), S(H(12), H(12, 20), H(12, 20), 60, None)),
        new("an older edit loses", H(12, 25), S(H(12), H(12, 20), H(12, 20), 60, None), S(H(12), H(13), H(12), 60, None), null),
        new("the same pieces with another stamp change nothing", H(12, 25), S(H(12), H(13), H(12, 10), 60, None), S(H(12), H(13), H(12, 15), 60, None), null),
        new("a discard from another device is taken", H(12, 10), S(H(12), H(13), H(12), 60, None), S(H(12), H(12), H(12, 5), 60, None, true), S(H(12), H(12), H(12, 5), 60, None, true)),
        new("a later piece from another device is taken with its counted list", H(13, 5), S(H(12), H(12, 20), H(12, 20), 60, None), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))])),
        new("an older app's +5 on piece 2 keeps our pieces and moves the allowance to cover it", H(13, 12), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("an older app's End on piece 2 keeps our pieces and allowance", H(13, 25), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 20), H(13, 20)), S(H(13), H(13, 20), H(13, 20), 60, [(H(12), H(12, 20))])),
        new("an older app's echo of piece 2 changes nothing", H(13, 25), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 40), H(13)), null),
        new("an older app's edit of a piece we already counted is a stale view and changes nothing", H(13, 15), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(12), H(12, 45), H(13, 10)), null),
        new("an older app's edit of our only piece keeps the allowance, which grows to cover it", H(12, 15), S(H(12), H(13), H(12), 60, None), S(H(12), H(13, 10), H(12, 10)), S(H(12), H(13, 10), H(12, 10), 70, None)),
        new("a stamp in the future is held to now", H(12, 10), null, S(H(12), H(13), H(16), 60, None), S(H(12), H(13), H(12, 10), 60, None)),
        new("the day's total is held to 120", H(12, 10), null, S(H(12), H(15), H(12), 120, None), S(H(12), H(14), H(12), 120, None)),
        // B1: an older app's +5 on a lunch we discarded makes a running lunch, never a "discarded" one that runs.
        new("B1: an older app's +5 on a discarded lunch is a running lunch (not discarded), its minutes count", H(12, 15), S(H(12), H(12), H(12, 5), 60, None, true), S(H(12), H(13, 5), H(12, 10)), S(H(12), H(13, 5), H(12, 10), 65, None, false)),
        new("B1: an older app's echo of the discarded lunch (still zero length) stays discarded and changes nothing", H(12, 15), S(H(12), H(12), H(12, 5), 60, None, true), S(H(12), H(12), H(12, 10)), null),
        new("B1: a discarded record that is not zero length is held to zero length", H(12, 10), null, S(H(12), H(13), H(12, 5), 60, None, true), S(H(12), H(12), H(12, 5), 60, None, true)),
        // S1: three file-writing devices, one older app (new phone N, PC with piece 2, older phone O). The older +5 reaches N before the PC's file.
        new("S1 step 1: N (holding piece 1) takes the older app's +5 on piece 2 (pieces unknown)", H(13, 12), S(H(12), H(12, 20), H(12, 20), 60, None), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 45), H(13, 10))),
        new("S1 step 2: then the PC's older file with the same start fills in the counted pieces and the allowance (covering the +5)", H(13, 14), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("S1 other order: the PC's file first, then the older +5, ends on the same record", H(13, 14), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("S1: an older record with the same start and no pieces adds nothing", H(13, 14), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 40), H(13)), null),
        // Same stamp, different records: every device ends on the same one.
        new("tie: same stamp, we hold unknown pieces and the other record carries them: take it", H(13, 14), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("tie + fill: same stamp, our pieces unknown and the other record carries them and a later end: take the other record whole (NIT: not just our end filled)", H(13, 14), S(H(13), H(13, 40), H(13, 10)), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("tie + fill: same stamp, our pieces unknown and the other record carries them but ends sooner: our end stays, pieces filled", H(13, 14), S(H(13), H(13, 45), H(13, 10)), S(H(13), H(13, 40), H(13, 10), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))])),
        new("tie: same stamp, we hold the pieces and the other record has none: keep ours", H(13, 14), S(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10)), null),
        new("tie: same stamp, the longer end outranks (taken)", H(12, 20), S(H(12), H(13), H(12, 10), 60, None), S(H(12), H(13, 5), H(12, 10), 65, None), S(H(12), H(13, 5), H(12, 10), 65, None)),
        new("tie: same stamp, the shorter end loses (kept ours): both devices end on the same record", H(12, 20), S(H(12), H(13, 5), H(12, 10), 65, None), S(H(12), H(13), H(12, 10), 60, None), null),
        // Rounding on receive: the allowance covers the piece to the tick (a tick over 65 minutes is 66).
        new("rounding: an older app's end 1 tick past 65 minutes in raises the allowance to 66", H(13, 12), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 45), H(13, 10), null, null, false, 1), S(H(13), H(13, 45), H(13, 10), 66, [(H(12), H(12, 20))], false, 1)),
        new("an older app's record with no stamp loses to ours", H(12, 30), S(H(12), H(12, 20), H(12, 20), 60, None), S(H(12), H(13)), null),
    ];

    public static readonly Equality[] Equalities =
    [
        new("the same lunch built twice (two lists) is equal", S(H(12), H(13), H(12), 60, [(H(11), H(11, 20))]), S(H(12), H(13), H(12), 60, [(H(11), H(11, 20))]), true),
        new("no pieces on both sides is equal", S(H(12), H(13), H(12), 60, None), S(H(12), H(13), H(12), 60, None), true),
        new("unknown pieces on both sides is equal", S(H(12), H(13), H(12)), S(H(12), H(13), H(12)), true),
        new("a different counted piece is not equal", S(H(12), H(13), H(12), 60, [(H(11), H(11, 20))]), S(H(12), H(13), H(12), 60, [(H(11), H(11, 25))]), false),
        new("one more counted piece is not equal", S(H(12), H(13), H(12), 60, [(H(11), H(11, 20))]), S(H(12), H(13), H(12), 60, [(H(11), H(11, 20)), (H(11, 30), H(11, 40))]), false),
        new("unknown pieces and no pieces are not equal", S(H(12), H(13), H(12), 60), S(H(12), H(13), H(12), 60, None), false),
        new("a different allowance is not equal", S(H(12), H(13), H(12), 60, None), S(H(12), H(13), H(12), 65, None), false),
        new("a different stamp is not equal", S(H(12), H(13), H(12), 60, None), S(H(12), H(13), H(12, 1), 60, None), false),
        new("discarded or not is not equal", S(H(12), H(12), H(12), 60, None, true), S(H(12), H(12), H(12), 60, None), false),
        new("a different end is not equal", S(H(12), H(13), H(12), 60, None), S(H(12), H(13, 5), H(12), 60, None), false),
    ];

    public static readonly Delivery[] Deliveries =
    [
        new("the same pieces: the other device has it", H(12, 30), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), true),
        new("the same current piece but other counted pieces: not yet", H(13, 30), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 40), H(13), 60, None), false),
        new("an older app on the same current piece (no pieces sent) has it", H(13, 30), S(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]), S(H(13), H(13, 40), H(13, 5)), true),
        new("a different allowance: not yet", H(13, 30), S(H(13), H(13, 45), H(13, 10), 65, None), S(H(13), H(13, 45), H(13, 5), 60, None), false),
        new("a newer edit on the other device counts as having it", H(13, 30), S(H(13), H(13, 40), H(13), 60, None), S(H(13), H(13, 20), H(13, 20), 60, None), true),
        new("a discarded lunch the other device still shows running: not yet", H(12, 30), S(H(12), H(12), H(12, 20), 60, None, true), S(H(12), H(13), H(12), 60, None), false),
    ];

    public static readonly Setting[] Settings =
    [
        new("off from on applies at once", true, null, null, false, H(12), 10, false, "applied", false, null, null),
        new("off from on applies at once during a session (stricter)", true, null, null, false, H(12), 10, true, "applied", false, null, null),
        new("on from off waits the delay", false, null, null, true, H(12), 10, false, "waiting", false, true, H(12, 10)),
        new("on from off during a session is refused", false, null, null, true, H(12), 10, true, "refused", false, null, null),
        new("on while the same wait runs keeps its time", false, true, H(12, 5), true, H(12, 6), 10, false, "waiting", false, true, H(12, 5)),
        new("off while an on waits drops the wait", false, true, H(12, 5), false, H(12, 6), 10, false, "applied", false, null, null),
        new("on when already on changes nothing", true, null, null, true, H(12), 10, false, "applied", true, null, null),
        new("on while a session runs refused even with a wait running", false, true, H(12, 5), true, H(12, 6), 10, true, "refused", false, true, H(12, 5)),
    ];

    public static readonly Ready[] Readies =
    [
        new("a due on takes effect when no session runs", false, true, H(12, 10), H(12, 10), false, true, null),
        new("a due on does not take effect during a session", false, true, H(12, 10), H(12, 30), true, false, true),
        new("an on not due yet waits", false, true, H(12, 10), H(12, 9), false, false, true),
        new("nothing waits, nothing changes", true, null, null, H(15), false, true, null),
    ];

    static DateTimeOffset T(int minutes) => Day.AddMinutes(minutes);

    public static SyncLunch ToLunch(Spec s) => new(T(s.Start), T(s.End).AddTicks(s.EndTicks), s.Edited is int e ? T(e) : null, s.Allowance,
        s.Counted?.Select(p => new LunchPiece(T(p.Start), T(p.End))).ToList(), s.Discarded);

    static int M(DateTimeOffset t) => (int)(t - Day).TotalMinutes;

    public static Spec FromLunch(SyncLunch l) => new(M(l.Start), M(l.End), l.EditedAt is DateTimeOffset e ? M(e) : null, l.Allowance,
        l.Counted?.Select(p => (M(p.Start), M(p.End))).ToArray(), l.Discarded, (l.End - Day).Ticks % TimeSpan.TicksPerMinute);

    static Spec? Orig(SyncLunch? l) => l is null ? null : FromLunch(l);

    public static Exp RunOp(Op c)
    {
        DateTimeOffset now = T(c.Now);
        SyncLunch? lunch = c.Lunch is Spec s ? ToLunch(s) : null;
        return c.Verb switch
        {
            "begin" => Exp.OfLunch(Orig(LunchDay.Begin(now, TimeSpan.FromMinutes(c.Number) + TimeSpan.FromTicks(c.NumberTicks)))),
            "count" => Exp.OfLunch(Orig(LunchDay.Count(lunch!, now))),
            "startAgain" => Exp.OfLunch(Orig(LunchDay.StartAgain(lunch!, now, c.Fallback))),
            "discard" => Exp.OfLunch(Orig(LunchDay.Discard(lunch!, now, c.Allowed))),
            "adjust" => Exp.OfLunch(Orig(LunchDay.Adjust(lunch!, now, TimeSpan.FromMinutes(c.Number) + TimeSpan.FromTicks(c.NumberTicks), c.Fallback))),
            "held" => Exp.OfLunch(Orig(LunchDay.Held(lunch!))),
            "remaining" => Exp.OfMinutes((int)LunchDay.Remaining(lunch!, now, c.Fallback).TotalMinutes),
            "canStart" => Exp.OfFlag(LunchDay.CanStart(lunch, now, c.Fallback)),
            "canDiscard" => Exp.OfFlag(LunchDay.CanDiscard(lunch, now, c.Allowed)),
            "autoStart" => Exp.OfFlag(LunchDay.AutoStartPending(lunch)),
            _ => throw new InvalidOperationException(c.Verb),
        };
    }

    public static bool SameAnswer(Exp a, Exp b) => a.Kind == b.Kind && a.Minutes == b.Minutes && a.Flag == b.Flag && SameSpec(a.Lunch, b.Lunch);

    public static bool SameSpec(Spec? a, Spec? b) =>
        a is null || b is null ? a is null && b is null
            : a.Start == b.Start && a.End == b.End && a.EndTicks == b.EndTicks && a.Edited == b.Edited && a.Allowance == b.Allowance && a.Discarded == b.Discarded
              && (a.Counted is null || b.Counted is null ? a.Counted is null && b.Counted is null : a.Counted.SequenceEqual(b.Counted));

    public static Spec? RunReceive(Receive c) => Orig(LunchDay.Receive(c.Ours is Spec o ? ToLunch(o) : null, ToLunch(c.Received), T(c.Now)));

    public static bool RunDelivery(Delivery c) =>
        LunchDelivery.Missing(ToLunch(c.Ours), [new LunchPeer("Phone", T(c.Now), ToLunch(c.Theirs))], T(c.Now)).Count == 0;

    static JsonNode? Node(Spec? s) => s is null ? null : new JsonObject
    {
        ["start"] = s.Start,
        ["end"] = s.End,
        ["edited"] = s.Edited,
        ["allowance"] = s.Allowance,
        ["counted"] = s.Counted is null ? null : new JsonArray(s.Counted.Select(p => (JsonNode)new JsonArray(p.Start, p.End)).ToArray()),
        ["discarded"] = s.Discarded,
        ["endTicks"] = s.EndTicks == 0 ? null : s.EndTicks,
    };

    static JsonNode? Node(Exp e) => new JsonObject { ["kind"] = e.Kind, ["lunch"] = Node(e.Lunch), ["minutes"] = e.Minutes, ["flag"] = e.Flag };

    /// <summary>The wire cases: a lunch and the JSON text the PC's serializer writes for it (what the sync file's "lunch" holds).</summary>
    public static readonly (string Name, Spec Lunch)[] Wires =
    [
        ("an older shape: start, end and stamp only", S(H(12), H(13), H(12))),
        ("the first piece: allowance and an empty counted list", S(H(12), H(13), H(12), 60, None)),
        ("two counted pieces", S(H(14), H(14, 30), H(14), 60, [(H(12), H(12, 20)), (H(13), H(13, 10))])),
        ("a discarded lunch", S(H(12), H(12), H(12, 5), 60, None, true)),
        ("no stamp", S(H(12), H(13))),
    ];

    public static string WireText(Spec s) => JsonSerializer.Serialize(ToLunch(s), SyncJson.Options);

}
