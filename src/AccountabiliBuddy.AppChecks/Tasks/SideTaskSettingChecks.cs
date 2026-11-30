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

/// <summary>App-level checks for "When I start a side task" (TaskSettingsService, SessionController): defaults in both modes, looser changes wait, stricter apply at once, during a session, restore.</summary>
internal static class SideTaskSettingChecks
{
    public static async Task RunAsync()
    {
        AppServicesWorld w = AppServicesWorld.Create();
        var clock = w.Clock;
        var engine = w.Engine;
        var sessions = w.Sessions;
        var wait = w.Wait;
        var service = w.Service;
        void ApplyPending() => w.ApplyPending();
        Task<TaskSettings> Pb() => w.PbAsync();
        // Defaults, both modes.
        Check("default: keep the timer running (fresh install)", service.Current.SideTask == StepAwayTimer.KeepTimerRunning && service.SideTaskNow == StepAwayTimer.KeepTimerRunning
            && TaskSettings.Default.SideTask == StepAwayTimer.KeepTimerRunning);
        TaskSettings old = JsonSerializer.Deserialize<TaskSettings>("{\"sessionActions\":3,\"nextStepTakesSlot\":true,\"stepAway\":\"PauseTimer\"}", SyncJson.Options)!;
        Check("default: a document saved before the setting reads as keep (and keeps its other values)",
            old.SideTask == StepAwayTimer.KeepTimerRunning && old.PendingSideTask is null && old.StepAway == StepAwayTimer.PauseTimer);
        Check("default: ProductaBuddy's copy starts with keep too (first write to it)",
            await service.SetSideTaskAsync(StepAwayTimer.KeepTimerRunning, GuidanceMode.Companion) && (await Pb()).SideTask == StepAwayTimer.KeepTimerRunning);

        // Directions, no session.
        Check("looser (keep -> pause): accepted, but waits; the setting stays keep for now",
            await service.SetSideTaskAsync(StepAwayTimer.PauseTimer) && service.Current.SideTask == StepAwayTimer.KeepTimerRunning
            && service.Current.PendingSideTask == StepAwayTimer.PauseTimer && service.Current.PendingSideTaskFrom == clock.GetUtcNow() + wait);
        DateTimeOffset? firstFrom = service.Current.PendingSideTaskFrom;
        clock.Now += TimeSpan.FromMinutes(3);
        Check("looser again while waiting: the wait keeps its time", await service.SetSideTaskAsync(StepAwayTimer.PauseTimer) && service.Current.PendingSideTaskFrom == firstFrom);
        ApplyPending();
        Check("before the wait ends: still keep", service.Current.SideTask == StepAwayTimer.KeepTimerRunning);
        clock.Now += TimeSpan.FromMinutes(8);
        ApplyPending();
        Check("after the wait, no session: pause takes effect", service.Current.SideTask == StepAwayTimer.PauseTimer && service.Current.PendingSideTask is null);
        Check("stricter (pause -> keep): at once", await service.SetSideTaskAsync(StepAwayTimer.KeepTimerRunning) && service.Current.SideTask == StepAwayTimer.KeepTimerRunning);
        await service.SetSideTaskAsync(StepAwayTimer.PauseTimer);
        Check("stricter drops a waiting pause", await service.SetSideTaskAsync(StepAwayTimer.KeepTimerRunning) && service.Current.PendingSideTask is null);
        Check("step-away setting untouched by side-task changes", service.Current.StepAway == StepAwayTimer.KeepTimerRunning && service.Current.PendingStepAway is null);

        // ProductaBuddy's copy follows the same rules.
        Check("ProductaBuddy copy: looser waits there, AccountabiliBuddy's untouched",
            await service.SetSideTaskAsync(StepAwayTimer.PauseTimer, GuidanceMode.Companion) && (await Pb()).PendingSideTask == StepAwayTimer.PauseTimer
            && (await Pb()).SideTask == StepAwayTimer.KeepTimerRunning && service.Current.PendingSideTask is null);
        Check("ProductaBuddy copy: stricter at once", await service.SetSideTaskAsync(StepAwayTimer.KeepTimerRunning, GuidanceMode.Companion)
            && (await Pb()).PendingSideTask is null);

        // During a session.
        Check("session start keeps the side-task setting it started with", sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30))
            && engine.State.SideTaskAtStart == StepAwayTimer.KeepTimerRunning && engine.State.StepAwayAtStart == StepAwayTimer.KeepTimerRunning);
        Check("during a session: pause is refused (this mode and the other)",
            !await service.SetSideTaskAsync(StepAwayTimer.PauseTimer) && !await service.SetSideTaskAsync(StepAwayTimer.PauseTimer, GuidanceMode.Companion)
            && service.Current.SideTask == StepAwayTimer.KeepTimerRunning && service.Current.PendingSideTask is null);
        Check("during a session: a mode switch to a Pause copy can't loosen it (stricter of start and now)",
            StepAwayTimerPolicy.ForSideTask(engine.State, StepAwayTimer.PauseTimer) == StepAwayTimer.KeepTimerRunning);
        string? note = await service.RestoreAsync(TaskSettings.Default with { SideTask = StepAwayTimer.PauseTimer }, GuidanceMode.Guarding);
        Check("restore during a session: a looser side-task value is refused with a note", note is not null && service.Current.SideTask == StepAwayTimer.KeepTimerRunning, note ?? "");
        Check("side task starts with the timer running (StartSideTask with SideTaskNow)",
            sessions.StartSideTask(TimeSpan.FromMinutes(5), service.SideTaskNow == StepAwayTimer.KeepTimerRunning) && engine.State.AwayTimerRuns);
        sessions.Return();
        engine.EndSession();

        // Started with Pause: the session keeps pausing side tasks unless the setting becomes stricter.
        await service.SetSideTaskAsync(StepAwayTimer.PauseTimer);
        clock.Now += wait + TimeSpan.FromSeconds(1);
        ApplyPending();
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        Check("started with Pause: side tasks pause", engine.State.SideTaskAtStart == StepAwayTimer.PauseTimer && service.SideTaskNow == StepAwayTimer.PauseTimer);
        Check("started with Pause: stricter keep mid-session applies at once",
            await service.SetSideTaskAsync(StepAwayTimer.KeepTimerRunning) && service.SideTaskNow == StepAwayTimer.KeepTimerRunning);
        engine.EndSession();

        // Restore with no session: looser waits through the service.
        string? note2 = await service.RestoreAsync(TaskSettings.Default with { SideTask = StepAwayTimer.PauseTimer }, GuidanceMode.Guarding);
        Check("restore with no session: a looser value waits (note says so)", note2 is not null && note2.Contains("side task") && service.Current.PendingSideTask == StepAwayTimer.PauseTimer
            && service.Current.SideTask == StepAwayTimer.KeepTimerRunning, note2 ?? "");

    }
}
