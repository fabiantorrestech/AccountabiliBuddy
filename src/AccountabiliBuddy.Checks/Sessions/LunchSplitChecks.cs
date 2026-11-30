using System.Text.Json;
using System.Text.Json.Nodes;
using AccountabiliBuddy.Core.Sync;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>LU1a (Core, ADR 88): split lunch and discard, from the parity tables (LunchSplitCases, also read by the Kotlin checks), plus the checks that need the C# types themselves.</summary>
internal static class LunchSplitChecks
{
    /// <summary>What an app from before ADR 88 reads of the lunch: three fields, the rest ignored.</summary>
    sealed record OldSyncLunch(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset? EditedAt = null);

    public static void Run(Action<string, bool, string> check)
    {
        foreach (LunchSplitCases.Op c in LunchSplitCases.Ops)
        {
            LunchSplitCases.Exp got = LunchSplitCases.RunOp(c);
            check($"lu1a/ops: {c.Name}", LunchSplitCases.SameAnswer(got, c.Expected), $"expected {Show(c.Expected)}, got {Show(got)}");
        }

        foreach (LunchSplitCases.Receive c in LunchSplitCases.Receives)
        {
            LunchSplitCases.Spec? got = LunchSplitCases.RunReceive(c);
            check($"lu1a/receive: {c.Name}", LunchSplitCases.SameSpec(got, c.Expected), $"expected {c.Expected}, got {got}");
        }

        foreach (LunchSplitCases.Equality c in LunchSplitCases.Equalities)
        {
            SyncLunch a = LunchSplitCases.ToLunch(c.A);
            SyncLunch b = LunchSplitCases.ToLunch(c.B);
            check($"lu1a/equality: {c.Name}", a.Equals(b) == c.Equal && (a == b) == c.Equal && (!c.Equal || a.GetHashCode() == b.GetHashCode()), $"expected {c.Equal}");
        }

        foreach (LunchSplitCases.Delivery c in LunchSplitCases.Deliveries)
        {
            check($"lu1a/delivery: {c.Name}", LunchSplitCases.RunDelivery(c) == c.Has, $"expected {c.Has}");
        }

        foreach (LunchSplitCases.Setting c in LunchSplitCases.Settings)
        {
            var start = new LunchDiscardSetting(c.Allowed, c.Pending, c.PendingFrom is int pf ? Moment(pf) : null);
            (LunchDiscardSetting got, LunchDiscardOutcome outcome) = start.Change(c.Wanted, Moment(c.Now), TimeSpan.FromMinutes(c.Wait), c.Session);
            bool same = outcome.ToString().Equals(c.Outcome, StringComparison.OrdinalIgnoreCase) && got.Allowed == c.ExpAllowed && got.Pending == c.ExpPending
                && (got.PendingFrom is DateTimeOffset g ? (int)(g - Moment(0)).TotalMinutes : (int?)null) == c.ExpPendingFrom;
            check($"lu1a/setting: {c.Name}", same, $"{outcome} {got}");
        }

        foreach (LunchSplitCases.Ready c in LunchSplitCases.Readies)
        {
            var start = new LunchDiscardSetting(c.Allowed, c.Pending, c.PendingFrom is int pf ? Moment(pf) : null);
            LunchDiscardSetting got = start.ApplyIfReady(Moment(c.Now), c.Session);
            check($"lu1a/setting: ready: {c.Name}", got.Allowed == c.ExpAllowed && got.Pending == c.ExpPending, $"{got}");
        }

        check("lu1a/setting: the default is on, nothing waiting", LunchDiscardSetting.Default == new LunchDiscardSetting(true, null, null), "");
        check("lu1a: the day's lunch is never over 120 minutes", LunchDay.MaxLength == TimeSpan.FromMinutes(120), "");

        // The wire: the PC's JSON for each lunch reads back as the same lunch, leaves out what is not set, and an older app's reader still reads it.
        foreach ((string name, LunchSplitCases.Spec spec) in LunchSplitCases.Wires)
        {
            SyncLunch lunch = LunchSplitCases.ToLunch(spec);
            string text = LunchSplitCases.WireText(spec);
            SyncLunch? back = JsonSerializer.Deserialize<SyncLunch>(text, SyncJson.Options);
            check($"lu1a/wire: {name}: reads back equal", back is not null && back.Equals(lunch), text);
            JsonObject node = JsonNode.Parse(text)!.AsObject();
            check($"lu1a/wire: {name}: only what is set is written",
                node.ContainsKey("counted") == (spec.Counted is not null) && node.ContainsKey("allowance") == (spec.Allowance is not null)
                && node.ContainsKey("discarded") == spec.Discarded && node.ContainsKey("editedAt") == (spec.Edited is not null), text);
            OldSyncLunch? old = JsonSerializer.Deserialize<OldSyncLunch>(text, SyncJson.Options);
            check($"lu1a/older reader: {name}: start, end and stamp read as before", old is not null && old.Start == lunch.Start && old.End == lunch.End && old.EditedAt == lunch.EditedAt, text);
        }

        // Missing means unknown, an empty list means none.
        SyncLunch? missing = JsonSerializer.Deserialize<SyncLunch>("{\"start\":\"2026-11-13T12:00:00+00:00\",\"end\":\"2026-11-13T13:00:00+00:00\"}", SyncJson.Options);
        SyncLunch? empty = JsonSerializer.Deserialize<SyncLunch>("{\"start\":\"2026-11-13T12:00:00+00:00\",\"end\":\"2026-11-13T13:00:00+00:00\",\"counted\":[]}", SyncJson.Options);
        check("lu1a/wire: a file without counted reads it as unknown (null), with [] as none", missing is { Counted: null, Allowance: null, Discarded: false } && empty is { Counted.Count: 0 }, "");

        ThreeDevices(check);

        // The older-app scenario end to end: an older app rewrites our lunch from its three fields, and receiving it keeps the counted pieces.
        SyncLunch ours = LunchSplitCases.ToLunch(new(LunchSplitCases.H(13), LunchSplitCases.H(13, 40), LunchSplitCases.H(13), 60, [(LunchSplitCases.H(12), LunchSplitCases.H(12, 20))]));
        string newText = JsonSerializer.Serialize(ours, SyncJson.Options);
        OldSyncLunch oldRead = JsonSerializer.Deserialize<OldSyncLunch>(newText, SyncJson.Options)!;
        string oldWrites = JsonSerializer.Serialize(oldRead with { End = oldRead.End.AddMinutes(5), EditedAt = oldRead.End }, SyncJson.Options);
        SyncLunch fromOld = JsonSerializer.Deserialize<SyncLunch>(oldWrites, SyncJson.Options)!;
        SyncLunch? taken = LunchDay.Receive(ours, fromOld, ours.End.AddMinutes(1));
        check("lu1a/older app: its +5 on our piece, rewritten from three fields, keeps the counted minutes",
            fromOld.Counted is null && taken is { Counted.Count: 1 } && taken.Counted![0].Length == TimeSpan.FromMinutes(20) && taken.End == ours.End.AddMinutes(5), $"{taken}");
    }

    /// <summary>S1/S4/B1 end to end on the Core rule: the three-device order in the review, both arrival orders, and the same older file read again.</summary>
    static void ThreeDevices(Action<string, bool, string> check)
    {
        static SyncLunch L(LunchSplitCases.Spec s) => LunchSplitCases.ToLunch(s);
        int H(int h, int m = 0) => LunchSplitCases.H(h, m);
        SyncLunch piece1 = L(new(H(12), H(12, 20), H(12, 20), 60, []));
        SyncLunch pcFile = L(new(H(13), H(13, 40), H(13), 60, [(H(12), H(12, 20))]));
        SyncLunch olderPlus = L(new(H(13), H(13, 45), H(13, 10)));
        SyncLunch wanted = L(new(H(13), H(13, 45), H(13, 10), 65, [(H(12), H(12, 20))]));
        SyncLunch? afterOlder = LunchDay.Receive(piece1, olderPlus, Moment(H(13, 12)));
        SyncLunch? finalA = LunchDay.Receive(afterOlder, pcFile, Moment(H(13, 14))) ?? afterOlder;
        SyncLunch? afterPc = LunchDay.Receive(piece1, pcFile, Moment(H(13, 1)));
        SyncLunch? finalB = LunchDay.Receive(afterPc, olderPlus, Moment(H(13, 12))) ?? afterPc;
        check("lu1a/3 devices: the older +5 before the PC's file keeps the counted piece", wanted.Equals(finalA), $"{finalA}");
        check("lu1a/3 devices: the PC's file before the older +5 ends on the same lunch", wanted.Equals(finalB), $"{finalB}");
        check("lu1a/3 devices: the same older file again (a fresh receiver) changes nothing", LunchDay.Receive(finalB, olderPlus, Moment(H(13, 20))) is null && LunchDay.Receive(finalA, pcFile, Moment(H(13, 20))) is null, "");

        // B1: the older +5 on a discarded lunch: running, not discarded; and nothing ever leaves a discarded lunch that runs.
        SyncLunch discarded = L(new(H(12), H(12), H(12, 5), 60, [], true));
        SyncLunch? plus5 = LunchDay.Receive(discarded, L(new(H(12), H(13, 5), H(12, 10))), Moment(H(12, 15)));
        check("lu1a/B1: an older app's +5 on a discarded lunch is a running lunch whose minutes count",
            plus5 is { Discarded: false, Allowance: 65 } && plus5.End == Moment(H(13, 5)) && LunchDay.IsRunning(plus5, Moment(H(12, 20))) && LunchDay.Used(plus5, Moment(H(12, 20))) == TimeSpan.FromMinutes(20), $"{plus5}");
        check("lu1a/B1: Held makes a discarded piece zero length", LunchDay.Held(L(new(H(12), H(13), H(12), 60, [], true))) is { Discarded: true } h && h.End == h.Start, "");

        // The rounding rule: whole minutes, a half away from zero, exact to the tick.
        check("lu1a/rounding: ceil to the tick, round half away from zero",
            LunchDay.CeilMinutes(TimeSpan.FromMinutes(60) + TimeSpan.FromTicks(1)) == 61 && LunchDay.CeilMinutes(TimeSpan.FromMinutes(60)) == 60
            && LunchDay.RoundMinutes(TimeSpan.FromSeconds(30)) == 1 && LunchDay.RoundMinutes(TimeSpan.FromSeconds(-30)) == -1
            && LunchDay.RoundMinutes(TimeSpan.FromSeconds(30) - TimeSpan.FromTicks(1)) == 0, "");
    }

    static DateTimeOffset Moment(int minutes) => new DateTimeOffset(2026, 11, 13, 0, 0, 0, TimeSpan.Zero).AddMinutes(minutes);

    static string Show(LunchSplitCases.Exp e) => e.Kind switch
    {
        "lunch" => e.Lunch is null ? "none" : e.Lunch.ToString(),
        "minutes" => $"{e.Minutes} min",
        _ => e.Flag.ToString() ?? "",
    };
}
