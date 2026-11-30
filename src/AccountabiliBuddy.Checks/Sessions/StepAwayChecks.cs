using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Sessions;

/// <summary>
/// Step away keeps the session timer running (ADR 77), and the mode survives a restart.
/// </summary>
internal static class StepAwayChecks
{
    public static void Run()
    {
        StepAway();
        StepAwayAfterRestart();
    }

    // Recovered checks, from "Step away keeps the timer running (ADR 77)".
    private static void StepAway()
    {
        Check("step away setting: default keeps the timer running", AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.Default == StepAwayTimer.KeepTimerRunning);
        Check("step away setting: keep -> pause is looser (waits), pause -> keep is not (at once), same -> not",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.IsLooser(StepAwayTimer.KeepTimerRunning, StepAwayTimer.PauseTimer)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.IsLooser(StepAwayTimer.PauseTimer, StepAwayTimer.KeepTimerRunning)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.IsLooser(StepAwayTimer.PauseTimer, StepAwayTimer.PauseTimer));
        Check("step away setting: a running session takes the stricter of start and now (a mode switch can't loosen it)",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.Stricter(StepAwayTimer.KeepTimerRunning, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.Stricter(StepAwayTimer.PauseTimer, StepAwayTimer.KeepTimerRunning) == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.Stricter(StepAwayTimer.PauseTimer, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer);
        Check("step away setting: only a break or an interruption follows it (side task, pause, lunch's own away don't)",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.KeepsTimerRunning(StepAwayTimer.KeepTimerRunning, AwayKind.Break)
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.KeepsTimerRunning(StepAwayTimer.KeepTimerRunning, AwayKind.Interrupted)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.KeepsTimerRunning(StepAwayTimer.KeepTimerRunning, AwayKind.SideTask)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.KeepsTimerRunning(StepAwayTimer.KeepTimerRunning, AwayKind.Paused)
            && !AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.KeepsTimerRunning(StepAwayTimer.PauseTimer, AwayKind.Break));

        var runClock = new TestClock(now);
        var runEngine = new AccountabiliBuddy.Core.Engine.SessionEngine(runClock);
        runEngine.StartManual(G(900), TimeSpan.FromMinutes(30));
        DateTimeOffset runEnd = runEngine.State.PhaseEndsAt!.Value;
        runClock.Now = now.AddMinutes(10);
        runEngine.StepAway(AwayKind.Break, keepTimerRunning: true);
        Check("timer running: away, enforcement stays on (not held), input can't flip it",
            runEngine.State is { IsAway: true, AwayTimerRuns: true, IsEnforcing: true, PausesEnforcement: false, CountdownFrozen: false } && !runEngine.SetAwayAtDesk(true));
        runClock.Now = now.AddMinutes(15);
        Check("timer running: the countdown keeps going", runEngine.State.CountdownTime(runClock.Now) == runClock.Now);
        runEngine.Return();
        Check("timer running: I'm back moves nothing", runEngine.State.PhaseEndsAt == runEnd && !runEngine.State.IsAway && !runEngine.State.AwayTimerRuns);
        runClock.Now = now.AddMinutes(20);
        runEngine.StepAway(AwayKind.Interrupted, keepTimerRunning: true);
        runClock.Now = now.AddMinutes(31);
        bool completed = false;
        runEngine.SessionCompleted += (_, _) => completed = true;
        runEngine.Tick();
        Check("timer running: the session ends on time while away", completed && !runEngine.State.IsActive);
        var oldClock = new TestClock(now);
        var oldEngine = new AccountabiliBuddy.Core.Engine.SessionEngine(oldClock);
        oldEngine.StartManual(G(900), TimeSpan.FromMinutes(30));
        oldClock.Now = now.AddMinutes(10);
        oldEngine.StepAway(AwayKind.Break, keepTimerRunning: false);
        oldClock.Now = now.AddMinutes(40);
        oldEngine.Tick();
        Check("pause timer (setting): today's step away, enforcement held, nothing ends while away",
            oldEngine.State is { IsActive: true, PausesEnforcement: true, AwayTimerRuns: false } && oldEngine.Return() == TimeSpan.FromMinutes(30)
            && oldEngine.State.PhaseEndsAt == now.AddMinutes(60));
        var lunchClock = new TestClock(now);
        var lunchEngine = new AccountabiliBuddy.Core.Engine.SessionEngine(lunchClock);
        lunchEngine.StartManual(G(900), TimeSpan.FromMinutes(30));
        lunchEngine.StepAway(AwayKind.Break, keepTimerRunning: true);
        lunchClock.Now = now.AddMinutes(5);
        Check("lunch while stepped away with the timer running: the away becomes lunch's (countdown paused from now, enforcement held)",
            lunchEngine.HoldAwayForLunch() && lunchEngine.State is { AwayTimerRuns: false, PausesEnforcement: true } && lunchEngine.State.AwaySince == now.AddMinutes(5)
            && !lunchEngine.HoldAwayForLunch());
        SessionState awayRunning = new(SessionMode.Manual, SessionPhase.Focus, G(900), now, now.AddMinutes(30), 0, AwayKind.Break, now.AddMinutes(10), AwayTimerRuns: true);
        Check("PC off during a step away with the timer running: an end that passed is passed (kept-end setting)",
            AccountabiliBuddy.Core.Engine.SessionGapPolicy.Decide(awayRunning, now.AddMinutes(20), now.AddMinutes(35), zone, PcOffSettings.Default with { KeepOriginalEnd = true }) == SessionGapOutcome.EndPassed);
        var awayRecord = new SessionRecord(now, SessionMode.Manual, G(900), now.AddMinutes(30), SessionEventKind.Completed, null,
            Away: [new AwayStretch(now.AddMinutes(10), now.AddMinutes(30), AwayKind.Break)]);
        IReadOnlyList<LocalWindow> focusWindows = AccountabiliBuddy.Core.Engine.DeepWork.Windows([awayRecord], [], _ => false, false, now.AddHours(1), zone);
        Check("focus totals: a step away the session ended in (timer running) is left out of focus (10 of 30 min count)",
            focusWindows.Sum(w => (w.End - w.Start).TotalMinutes) == 10, J(focusWindows));

    }

    // Recovered checks, from "Step away fix round: the mode survives a restart".
    private static void StepAwayAfterRestart()
    {
        var rsClock = new TestClock(now);
        var rsEngine = new AccountabiliBuddy.Core.Engine.SessionEngine(rsClock);
        rsEngine.StartManual(G(900), TimeSpan.FromMinutes(60));
        rsEngine.RememberStepAway(StepAwayTimer.KeepTimerRunning);
        Check("restart: the session keeps the step-away setting it started with (once)",
            rsEngine.State.StepAwayAtStart == StepAwayTimer.KeepTimerRunning && !rsEngine.RememberStepAway(StepAwayTimer.PauseTimer));
        // A ProductaBuddy switch mid-session makes the active copy say Pause; then the app restarts (checkpoint saved and read back).
        var webJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        SessionCheckpoint savedCheckpoint = JsonSerializer.Deserialize<SessionCheckpoint>(JsonSerializer.Serialize(rsEngine.CreateCheckpoint(), webJson), webJson)!;
        var rsEngine2 = new AccountabiliBuddy.Core.Engine.SessionEngine(new TestClock(now.AddMinutes(10)));
        bool resumed = rsEngine2.Restore(savedCheckpoint);
        Check("restart: start Keep -> mode switch to a Pause copy -> restart -> a step away still keeps the timer running",
            resumed && rsEngine2.State.StepAwayAtStart == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(rsEngine2.State, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        Check("restart: a session saved before the setting was kept reads as keeping the timer running",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(rsEngine2.State with { StepAwayAtStart = null }, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        Check("restart: started with Pause, the setting now Keep (stricter) applies; no session: the setting as it is",
            AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(rsEngine2.State with { StepAwayAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.KeepTimerRunning) == StepAwayTimer.KeepTimerRunning
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(rsEngine2.State with { StepAwayAtStart = StepAwayTimer.PauseTimer }, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer
            && AccountabiliBuddy.Core.Engine.StepAwayTimerPolicy.ForStepAway(SessionState.Idle, StepAwayTimer.PauseTimer) == StepAwayTimer.PauseTimer);
        var lunchLog = new List<SessionState>();
        var lunchClock2 = new TestClock(now);
        var lunchEngine2 = new AccountabiliBuddy.Core.Engine.SessionEngine(lunchClock2);
        lunchEngine2.StartManual(G(900), TimeSpan.FromMinutes(60));
        lunchEngine2.StepAway(AwayKind.Interrupted, keepTimerRunning: true);
        lunchEngine2.StateChanged += (_, state) => lunchLog.Add(state);
        lunchClock2.Now = now.AddMinutes(5);
        lunchEngine2.HoldAwayForLunch();
        Check("lunch after a running-timer interruption: the interruption ends and lunch's own away (a break) starts, so both are logged",
            lunchLog.Count == 2 && !lunchLog[0].IsAway && lunchLog[1] is { Away: AwayKind.Break, AwayTimerRuns: false } && lunchLog[1].AwaySince == now.AddMinutes(5));

    }
}
