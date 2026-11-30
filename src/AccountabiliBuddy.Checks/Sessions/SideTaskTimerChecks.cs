using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// Side tasks keep the session timer running by default (a setting); breaks never freeze (ADR 77).
/// </summary>
internal static class SideTaskTimerChecks
{
    public static void Run()
    {
        SideTasksAndBreaks();
    }

    // Recovered checks, from "M3.2: side tasks keep the timer running by default (setting); breaks never freeze (ADR 77)".
    private static void SideTasksAndBreaks()
    {
        Check("side task setting: same rules as step away (default keep; keep->pause looser; pause->keep at once)",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.Default == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.IsLooser(StepAwayTimer.KeepTimerRunning, StepAwayTimer.PauseTimer)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.IsLooser(StepAwayTimer.PauseTimer, StepAwayTimer.KeepTimerRunning));

        // Focus, Keep: the countdown runs, the session ends on time during the side task, enforcement stays on, its length still asks.
        var kc = new TestClock(now);
        var k = new AccountabiliBuddy.Core.Engine.SessionEngine(kc);
        k.StartManual(G(950), TimeSpan.FromMinutes(30));
        DateTimeOffset kEnd = k.State.PhaseEndsAt!.Value;
        kc.Now = now.AddMinutes(10);
        Check("side task keep: started with the timer running, enforcement on, its own end kept",
            k.StartSideTask(TimeSpan.FromMinutes(5), keepTimerRunning: true)
            && k.State is { Away: AwayKind.SideTask, AwayTimerRuns: true, CountdownFrozen: false, PausesEnforcement: false, IsEnforcing: true, AwayPausesInFocus: false }
            && k.State.AwayEndsAt == now.AddMinutes(15) && !k.SetAwayAtDesk(true));
        kc.Now = now.AddMinutes(16);
        Check("side task keep: +5 still works from its end", k.ExtendSideTask(TimeSpan.FromMinutes(5)) && k.State.AwayEndsAt == now.AddMinutes(21));
        Check("side task keep: the countdown keeps going", k.State.CountdownTime(kc.Now) == kc.Now);
        var kBack = k.Return();
        Check("side task keep: back moves nothing (time away still measured)", kBack == TimeSpan.FromMinutes(6) && k.State.PhaseEndsAt == kEnd && !k.State.IsAway && !k.State.AwayTimerRuns);
        kc.Now = now.AddMinutes(20);
        k.StartSideTask(TimeSpan.FromMinutes(15), keepTimerRunning: true);
        bool kDone = false;
        SessionState? kBefore = null;
        k.SessionCompleted += (_, s) => { kDone = true; kBefore = s; };
        kc.Now = now.AddMinutes(30);
        k.Tick();
        Check("side task keep: the session ends on time during the side task", kDone && !k.State.IsActive && kBefore?.Away == AwayKind.SideTask);
        var sideRecord = new SessionRecord(now, SessionMode.Manual, G(950), now.AddMinutes(30), SessionEventKind.Completed, null,
            Away: [new AwayStretch(now.AddMinutes(20), now.AddMinutes(30), AwayKind.SideTask)]);
        IReadOnlyList<LocalWindow> sideFocus = AccountabiliBuddy.Core.Engine.DeepWork.Windows([sideRecord], [], _ => false, false, now.AddHours(1), zone);
        Check("side task keep: the side task the session ended in is left out of focus (20 of 30 min count)",
            sideFocus.Sum(w => (w.End - w.Start).TotalMinutes) == 20, J(sideFocus));

        // Pomodoro with Keep: focus ends on time into the break, the side task carries on, nothing freezes.
        var ps2 = new PomodoroSettings(TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), 4);
        var pkc = new TestClock(now);
        var pk = new AccountabiliBuddy.Core.Engine.SessionEngine(pkc);
        pk.StartPomodoro(G(951), ps2);
        pkc.Now = now.AddMinutes(20);
        pk.StartSideTask(TimeSpan.FromMinutes(15), keepTimerRunning: true);
        pkc.Now = now.AddMinutes(26);
        pk.Tick();
        Check("side task keep (Pomodoro): focus ends on time, the break starts on time with the side task still on",
            pk.State.Phase == SessionPhase.ShortBreak && pk.State.PhaseStartedAt == now.AddMinutes(25) && pk.State.Away == AwayKind.SideTask && pk.State.AwayTimerRuns);
        pkc.Now = now.AddMinutes(31);
        pk.Tick();
        Check("side task keep (Pomodoro): the next focus starts on time and keeps running",
            pk.State.Phase == SessionPhase.Focus && pk.State.PhaseStartedAt == now.AddMinutes(30) && !pk.State.CountdownFrozen && !pk.State.AwayPausesInFocus);

        // Focus, Pause: today's behaviour (frozen, enforcement on, end moves on by the time away).
        var fc = new TestClock(now);
        var f = new AccountabiliBuddy.Core.Engine.SessionEngine(fc);
        f.StartManual(G(952), TimeSpan.FromMinutes(30));
        fc.Now = now.AddMinutes(10);
        f.StartSideTask(TimeSpan.FromMinutes(5), keepTimerRunning: false);
        Check("side task pause (focus): countdown frozen, enforcement still on",
            f.State is { CountdownFrozen: true, AwayTimerRuns: false, AwayPausesInFocus: false, PausesEnforcement: false });
        fc.Now = now.AddHours(2);
        f.Tick();
        Check("side task pause (focus): nothing runs out meanwhile; back moves the end on", f.State.IsActive && f.Return() == TimeSpan.FromMinutes(110)
            && f.State.PhaseEndsAt == now.AddMinutes(140));

        // Break never freezes (the reported escape hatch), whatever the setting.
        foreach (bool keep in new[] { false, true })
        {
            var bc = new TestClock(now);
            var b = new AccountabiliBuddy.Core.Engine.SessionEngine(bc);
            b.StartPomodoro(G(953), ps2);
            bc.Now = now.AddMinutes(25);
            b.Tick();
            bc.Now = now.AddMinutes(26);
            string tag = keep ? "keep" : "pause";
            Check($"break ({tag}): a side task in a break doesn't freeze it",
                b.State.Phase == SessionPhase.ShortBreak && !b.State.IsEnforcing && b.StartSideTask(TimeSpan.FromMinutes(15), keep)
                && !b.State.CountdownFrozen && b.State.AwayTimerRuns && b.State.AwayPausesInFocus == !keep && b.State.PhaseEndsAt == now.AddMinutes(30));
            bc.Now = now.AddMinutes(29);
            b.Tick();
            Check($"break ({tag}): still the break before its end, countdown live", b.State.Phase == SessionPhase.ShortBreak && b.State.CountdownTime(bc.Now) == bc.Now);
            bc.Now = now.AddMinutes(32);
            b.Tick();
            if (keep)
            {
                Check("break (keep): the break ends on time, focus starts and keeps running with the side task on",
                    b.State.Phase == SessionPhase.Focus && b.State.PhaseStartedAt == now.AddMinutes(30) && b.State.AwayTimerRuns && !b.State.CountdownFrozen
                    && b.State.PhaseEndsAt == now.AddMinutes(55));
            }
            else
            {
                Check("break (pause): the break ends on time; focus starts frozen from its start (carry into focus)",
                    b.State.Phase == SessionPhase.Focus && b.State.PhaseStartedAt == now.AddMinutes(30) && b.State.CountdownFrozen && b.State.AwaySince == now.AddMinutes(30)
                    && !b.State.AwayTimerRuns && !b.State.AwayPausesInFocus && b.State.Away == AwayKind.SideTask && !b.State.PausesEnforcement
                    && b.State.AwayEndsAt == now.AddMinutes(41));
                bc.Now = now.AddHours(2);
                b.Tick();
                Check("break (pause): while on the side task in focus nothing runs out", b.State.Phase == SessionPhase.Focus && b.State.PhaseEndsAt == now.AddMinutes(55));
                b.Return();
                Check("break (pause): back gives the focus its full length", b.State.PhaseEndsAt == now.AddHours(2) + ps2.FocusLength && !b.State.IsAway);
            }
        }

        var rbc = new TestClock(now);
        var rb = new AccountabiliBuddy.Core.Engine.SessionEngine(rbc);
        rb.StartPomodoro(G(954), ps2);
        rbc.Now = now.AddMinutes(25);
        rb.Tick();
        rb.StartSideTask(TimeSpan.FromMinutes(5), keepTimerRunning: false);
        rbc.Now = now.AddMinutes(28);
        rb.Return();
        Check("break (pause): back before the break ends -> the break end never moved", rb.State.PhaseEndsAt == now.AddMinutes(30) && !rb.State.AwayPausesInFocus);

        // Start value kept: stricter-of after a restart and a mode switch.
        var sc = new TestClock(now);
        var se = new AccountabiliBuddy.Core.Engine.SessionEngine(sc);
        se.StartManual(G(955), TimeSpan.FromMinutes(60));
        se.RememberSideTask(StepAwayTimer.KeepTimerRunning);
        Check("side task start value: kept once per session", se.State.SideTaskAtStart == StepAwayTimer.KeepTimerRunning && !se.RememberSideTask(StepAwayTimer.PauseTimer)
            && !new AccountabiliBuddy.Core.Engine.SessionEngine(sc).RememberSideTask(StepAwayTimer.PauseTimer));
        var wj = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        SessionCheckpoint sideCp = JsonSerializer.Deserialize<SessionCheckpoint>(JsonSerializer.Serialize(se.CreateCheckpoint(), wj), wj)!;
        var se2 = new AccountabiliBuddy.Core.Engine.SessionEngine(new TestClock(now.AddMinutes(10)));
        Check("side task start value: start Keep -> mode switch to a Pause copy -> restart -> a side task still keeps the timer running",
            se2.Restore(sideCp) && se2.State.SideTaskAtStart == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(se2.State, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        Check("side task start value: a session saved before it was kept reads as keep",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(se2.State with { SideTaskAtStart = null }, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        Check("side task start value: started Pause + now Keep -> Keep (stricter at once); Pause + Pause -> Pause; no session -> the setting",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(se2.State with { SideTaskAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.KeepTimerRunning) == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(se2.State with { SideTaskAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(SessionState.Idle, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer);
        Check("side task start value: independent of the step-away one",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForSideTask(se2.State with { StepAwayAtStart = StepAwayTimer.KeepTimerRunning, SideTaskAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(se2.State with { StepAwayAtStart = StepAwayTimer.KeepTimerRunning, SideTaskAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        var restoredRunning = new AccountabiliBuddy.Core.Engine.SessionEngine(new TestClock(now.AddMinutes(5)));
        var runCpEngine = new AccountabiliBuddy.Core.Engine.SessionEngine(new TestClock(now));
        runCpEngine.StartManual(G(956), TimeSpan.FromMinutes(30));
        runCpEngine.StartSideTask(TimeSpan.FromMinutes(10), keepTimerRunning: true);
        SessionCheckpoint runCp = JsonSerializer.Deserialize<SessionCheckpoint>(JsonSerializer.Serialize(runCpEngine.CreateCheckpoint(), wj), wj)!;
        Check("side task keep: a restart mid side task keeps the timer running", restoredRunning.Restore(runCp)
            && restoredRunning.State is { Away: AwayKind.SideTask, AwayTimerRuns: true, CountdownFrozen: false } && restoredRunning.State.AwayEndsAt == now.AddMinutes(10));

        // Lunch keeps its own rule: a side task with the timer running becomes lunch's paused away; a paused one stays as it was.
        var lc = new TestClock(now);
        var le = new AccountabiliBuddy.Core.Engine.SessionEngine(lc);
        le.StartManual(G(957), TimeSpan.FromMinutes(60));
        le.StartSideTask(TimeSpan.FromMinutes(10), keepTimerRunning: true);
        var leLog = new List<SessionState>();
        le.StateChanged += (_, s) => leLog.Add(s);
        lc.Now = now.AddMinutes(5);
        Check("lunch during a side task with the timer running: the side task ends, lunch's paused away starts (two stretches)",
            le.HoldAwayForLunch() && leLog.Count == 2 && !leLog[0].IsAway && leLog[1] is { Away: AwayKind.Break, AwayTimerRuns: false, PausesEnforcement: true }
            && leLog[1].AwaySince == now.AddMinutes(5));
        var le2 = new AccountabiliBuddy.Core.Engine.SessionEngine(new TestClock(now));
        le2.StartManual(G(958), TimeSpan.FromMinutes(60));
        le2.StartSideTask(TimeSpan.FromMinutes(10), keepTimerRunning: false);
        Check("lunch during a paused side task: unchanged (nothing to hand over)", !le2.HoldAwayForLunch() && le2.State.Away == AwayKind.SideTask);

        // M3 cleanup 3: lunch during a side task in a break: the side task ends first (two stretches), no timing changes.
        foreach (bool keep in new[] { true, false })
        {
            var lbc = new TestClock(now);
            var lb = new AccountabiliBuddy.Core.Engine.SessionEngine(lbc);
            lb.StartPomodoro(G(960), ps2);
            lbc.Now = now.AddMinutes(25);
            lb.Tick();
            lbc.Now = now.AddMinutes(26);
            lb.StartSideTask(TimeSpan.FromMinutes(10), keep);
            var lbLog = new List<SessionState>();
            lb.StateChanged += (_, s) => lbLog.Add(s);
            lbc.Now = now.AddMinutes(27);
            bool done = lb.EndBreakForLunch();
            Check($"lunch in a break during a side task ({(keep ? "keep" : "pause")}): the side task ends, then lunch's away starts (two stretches)",
                done && lbLog.Count == 2 && lbLog[0].Away is null && lbLog[0].Phase == SessionPhase.ShortBreak && lbLog[1].Away == AwayKind.Break && lbLog[1].Phase == SessionPhase.Focus
                && lbLog[1].AwaySince == now.AddMinutes(27));
            var plainClock = new TestClock(now);
            var plainLunch = new AccountabiliBuddy.Core.Engine.SessionEngine(plainClock);
            plainLunch.StartPomodoro(G(961), ps2);
            plainClock.Now = now.AddMinutes(25);
            plainLunch.Tick();
            plainClock.Now = now.AddMinutes(27);
            plainLunch.EndBreakForLunch();
            Check($"lunch in a break during a side task ({(keep ? "keep" : "pause")}): same timing as lunch without a side task",
                lb.State.PhaseStartedAt == plainLunch.State.PhaseStartedAt && lb.State.PhaseEndsAt == plainLunch.State.PhaseEndsAt);
        }
    }
}
