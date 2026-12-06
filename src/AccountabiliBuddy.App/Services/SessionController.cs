using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Storage;
using AccountabiliBuddy.Core.Sync;
using Avalonia.Threading;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Drives the <see cref="SessionEngine"/> once a second on the UI thread and keeps it in step with the
/// configuration. Views and the tray read session state from here.
/// </summary>
public sealed class SessionController : IDisposable
{
    public const int MinTestMinutes = 1;
    public const int MaxTestMinutes = 60;

    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    // A session's focus counts as not run yet for this long after it began (the run-into-lunch card's Adjust).
    private static readonly TimeSpan FreshFocus = TimeSpan.FromMinutes(1);

    // The shortest a timed session may be made (the run-into-lunch card's "Adjust"), as short as one may be started.
    private static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(1);

    private readonly SessionEngine _engine;
    private readonly ConfigurationService _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _timer;
    private readonly Func<long>? _elapsedMilliseconds;

    /// <param name="elapsedMilliseconds">An elapsed-time counter that counts sleep and can't be set (<see cref="Environment.TickCount64"/>),
    /// to measure the time between ticks; null measures it on <paramref name="timeProvider"/> (checks with a fake clock).</param>
    public SessionController(
        SessionEngine engine, ConfigurationService configuration, TimeProvider timeProvider, Func<long>? elapsedMilliseconds = null)
    {
        _engine = engine;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _elapsedMilliseconds = elapsedMilliseconds;

        _engine.StateChanged += (_, state) =>
        {
            // The zone a session starts in is kept for it (a resumed one keeps its saved zone, set before it is put back).
            if (!state.IsActive)
            {
                _sessionZone = null;
            }
            else
            {
                _sessionZone ??= _timeProvider.LocalTimeZone;
            }

            StateChanged?.Invoke(this, state);
        };
        _engine.SessionCompleted += (_, state) => SessionCompleted?.Invoke(this, state);

        _timer = new DispatcherTimer { Interval = TickInterval };
        _timer.Tick += OnTick;
    }

    public SessionState State => _engine.State;

    /// <summary>True during a focus phase. Ending early and editing settings need friction / are locked.</summary>
    public bool IsEnforcing => _engine.State.IsEnforcing;

    public DateTimeOffset Now => _timeProvider.GetUtcNow();

    public TimeProvider TimeProvider => _timeProvider;

    /// <summary>
    /// Friction for ending the running session early: the configured wait and reason, or none for a session that ends on
    /// command (see <see cref="BypassPolicy.ForSession"/>).
    /// </summary>
    public BypassSettings BypassSettings => BypassPolicy.ForSession(_configuration.Current.Bypass, State);

    /// <summary>A scheduled block or a session with no set end: it ends at once, with no wait or reason.</summary>
    public bool EndsOnCommand => BypassPolicy.EndsOnCommand(State);

    /// <summary>Reason given the last time a focus session was ended early (also logged via <see cref="SessionEnded"/>).</summary>
    public string? LastEarlyEndReason { get; private set; }

    // When the timer last ticked, to notice the PC sleeping through a session (ADR 60).
    private DateTimeOffset _lastTickAt;
    private long _lastTickElapsed;

    // The time zone the running session started in (PC-SESS-2); null when no session runs.
    private TimeZoneInfo? _sessionZone;

    /// <summary>The id of the time zone the running session started in, for its checkpoint; null when no session runs.</summary>
    public string? SessionTimeZoneId => _sessionZone?.Id;

    public event EventHandler<SessionState>? StateChanged;

    /// <summary>Raised every second, for countdown displays.</summary>
    public event EventHandler? Ticked;

    /// <summary>Raised with the finished state when a session runs out on its own (not when ended by the user).</summary>
    public event EventHandler<SessionState>? SessionCompleted;

    /// <summary>Raised when the user ends a session by hand (with the friction reason, if one was required).</summary>
    public event EventHandler<SessionEnd>? SessionEnded;

    /// <summary>Raised when the user adds time to a side task, with the reason they gave (for the activity log).</summary>
    public event EventHandler<SideTaskExtension>? SideTaskExtended;

    /// <summary>Raised with the new state when "+10 min" lengthened the running focus phase (for the activity log).</summary>
    public event EventHandler<SessionState>? FocusExtended;

    /// <summary>
    /// Raised at launch when a session saved before the app stopped was put back (before catching up), after a sleep the session
    /// survived, and after a forward network-time step it was moved on by: the stretch from LastAliveAt to ResumedAt is time off.
    /// </summary>
    public event EventHandler<SessionResume>? SessionResumed;

    /// <summary>True while a saved session is being put back: its StateChanged continues a session rather than starting one.</summary>
    public bool IsResuming { get; private set; }

    /// <summary>True during the catch-up after a gap: a phase that runs out here ran out while the PC was off, so it isn't "done".</summary>
    public bool IsCatchingUp { get; private set; }

    /// <summary>ADR 60: what to do when the PC went off during a session. Set by the app.</summary>
    public Func<PcOffSettings> OffSettings { get; set; } = () => PcOffSettings.Default;

    /// <summary>ADR 60: a stretch with the PC off, asleep or the app closed was handled.</summary>
    public event EventHandler<SessionGapReport>? SessionGapHandled;

    public SessionCheckpoint CreateCheckpoint() => _engine.CreateCheckpoint();

    /// <summary>
    /// How long a session the user starts plans first (the stage before its focus countdown), or null for none. Set by
    /// <see cref="PlanFirstService"/>; a test session never plans.
    /// </summary>
    public Func<TimeSpan?> PlanningLength { get; set; } = () => null;

    /// <summary>"I'm ready", the first task ticked or Start on the "Ready?" card: planning ends and the focus countdown starts fresh.</summary>
    /// <returns>False when the session isn't planning, or the user is away.</returns>
    public bool EndPlanning()
    {
        return _engine.EndPlanning();
    }

    /// <summary>+2, +5 or +15 on the "Ready?" card: planning goes on for that long more (still not focus time).</summary>
    /// <returns>False when the session isn't planning, or the user is away.</returns>
    public bool ExtendPlanning(TimeSpan extra)
    {
        return _engine.ExtendPlanning(extra);
    }

    /// <param name="saved">The session saved before the app last stopped, if any; a running one is resumed.</param>
    /// <returns>The resumed session, or null when nothing was resumed.</returns>
    public SessionResume? Start(SavedSession? saved)
    {
        SessionResume? resume = saved is null ? null : TryResume(saved);

        // Tick immediately so a resumed session catches up on phases that ran out while the app was closed.
        CatchUp();
        _lastTickAt = Now;
        _lastTickElapsed = _elapsedMilliseconds?.Invoke() ?? 0;
        _timer.Start();
        return resume;
    }

    /// <summary>
    /// ADR 85, rule R1: the session live on another device of the group now, or null. While one is, no real session starts here
    /// (<see cref="StartManual"/>, <see cref="StartPomodoro"/>, <see cref="StartFocusThenBreak"/> return false); a test session, a
    /// session already running and putting a saved session back at launch are never held by it. Set by the app.
    /// </summary>
    public Func<GroupSessionLive?> LiveElsewhere { get; set; } = static () => null;

    /// <summary>The device whose live session holds Start back, or null when a session may start here.</summary>
    public GroupSessionLive? StartBlockedBy => _engine.State.IsActive ? null : LiveElsewhere();

    public bool StartManual(Guid profileId, TimeSpan? duration)
    {
        return StartBlockedBy is null && Started(_engine.StartManual(profileId, duration, PlanningLength()));
    }

    /// <summary>"When I step away" in effect now (ADR 77): kept with each session as it starts. Set by the app.</summary>
    public Func<StepAwayTimer> StepAwaySetting { get; set; } = () => StepAwayTimerPolicy.Default;

    /// <summary>"When I start a side task" in effect now (ADR 77): kept with each session as it starts. Set by the app.</summary>
    public Func<StepAwayTimer> SideTaskSetting { get; set; } = () => StepAwayTimerPolicy.Default;

    // A session that just started keeps the step-away and side-task settings it started with (in its state and checkpoint).
    private bool Started(bool started)
    {
        if (started)
        {
            _engine.RememberStepAway(StepAwaySetting());
            _engine.RememberSideTask(SideTaskSetting());
        }

        return started;
    }

    /// <summary>
    /// True while a session hasn't run any focus to speak of: it is planning, or its focus began less than a minute ago. Only
    /// then is choosing a shorter length free (<see cref="ShortenFocusEnd"/>); after that, ending sooner is the end-early flow.
    /// </summary>
    public bool HasNotRunFocus =>
        State.IsActive && !State.IsAway && (State.IsPlanning || State.PhaseStartedAt is DateTimeOffset started && Now - started <= FreshFocus);

    /// <summary>
    /// "Adjust" on the run-into-lunch card: the timed session ends at <paramref name="newEnd"/> instead (see
    /// <see cref="SessionEngine.ShortenFocusEnd"/>), as if that length had been chosen at the start. Never lengthens a session,
    /// and never once focus has run (<see cref="HasNotRunFocus"/>): cutting that is ending early, with its wait and reason.
    /// </summary>
    /// <returns>False when it can't be shortened that way.</returns>
    public bool ShortenFocusEnd(DateTimeOffset newEnd)
    {
        return HasNotRunFocus && _engine.ShortenFocusEnd(newEnd, ShortestSession);
    }

    /// <summary>
    /// A test session of <paramref name="minutes"/> (1-60): enforcement, prompts, cues and the overlay run as in a real
    /// session, but it is never counted, logged, synced, shown to linked devices or resumed, and "End test" ends it at once.
    /// </summary>
    /// <returns>False when a session is already running or the length is out of range.</returns>
    public bool StartTest(Guid profileId, int minutes)
    {
        if (minutes is < MinTestMinutes or > MaxTestMinutes)
        {
            return false;
        }

        return Started(_engine.StartTest(profileId, TimeSpan.FromMinutes(minutes)));
    }

    public bool StartPomodoro(Guid profileId, int? totalCycles)
    {
        PomodoroSettings settings = _configuration.Current.PomodoroDefaults with { TotalCycles = totalCycles };
        return StartBlockedBy is null && Started(_engine.StartPomodoro(profileId, settings, planning: PlanningLength()));
    }

    /// <summary>One focus block followed by one break, then the session ends (quick session with a break).</summary>
    public bool StartFocusThenBreak(Guid profileId, TimeSpan focus, TimeSpan breakLength)
    {
        // One cycle never reaches the long-break count, so the single break is shown as a short break.
        var settings = new PomodoroSettings(focus, breakLength, breakLength, CyclesBeforeLongBreak: 2, TotalCycles: 1);
        return StartBlockedBy is null && Started(_engine.StartPomodoro(profileId, settings, breakAfterLastCycle: true, planning: PlanningLength()));
    }

    /// <summary>
    /// The user steps away until <see cref="Return"/> (see <see cref="StepAwayService"/>): with <paramref name="keepTimerRunning"/> the
    /// countdown keeps going and enforcement stays on (ADR 77), otherwise the countdown pauses (lunch always pauses it).
    /// </summary>
    /// <returns>False with no session running or when already away.</returns>
    public bool StepAway(AwayKind kind, bool keepTimerRunning)
    {
        return _engine.StepAway(kind, keepTimerRunning);
    }

    /// <summary>Lunch starts while stepped away with the timer running: the away becomes lunch's (see <see cref="SessionEngine.HoldAwayForLunch"/>).</summary>
    public bool HoldAwayForLunch()
    {
        return _engine.HoldAwayForLunch();
    }

    /// <summary>
    /// "Pause timer" (ADR 76): the countdown freezes until <see cref="Return"/> (Resume) and the session ends that much later, while
    /// enforcement keeps running as in focus (<see cref="SessionEngine.PauseTimer"/>). Logged apart from stepping away. It never
    /// shortens a wait, ends the session or unlocks anything.
    /// </summary>
    /// <returns>False with no session running or when already away or paused.</returns>
    public bool PauseTimer()
    {
        return _engine.PauseTimer();
    }

    /// <summary>
    /// A side task (see <see cref="StepAwayService"/>): enforcement keeps running; with <paramref name="keepTimerRunning"/> the countdown
    /// keeps going (ADR 77), otherwise it pauses like a step away (never in a break, see <see cref="SessionEngine.StartSideTask"/>).
    /// </summary>
    /// <returns>False with no session running or when already away.</returns>
    public bool StartSideTask(TimeSpan length, bool keepTimerRunning)
    {
        return _engine.StartSideTask(length, keepTimerRunning);
    }

    /// <summary>+5 minutes on the running side task; <paramref name="reason"/> is what the user typed for it (logged, sealed).</summary>
    /// <returns>False when no side task is running.</returns>
    public bool ExtendSideTask(TimeSpan extra, string reason)
    {
        if (!_engine.ExtendSideTask(extra))
        {
            return false;
        }

        SideTaskExtended?.Invoke(this, new SideTaskExtension(_engine.State, reason));
        return true;
    }

    /// <summary>
    /// "+10 min": the running timed manual focus phase gets <paramref name="extra"/> more, at once (the stricter direction; see
    /// <see cref="SessionEngine.ExtendFocus"/>). Every view reads the new end from the session's state.
    /// </summary>
    /// <returns>False when it was refused (planning, a break, away, Pomodoro, no set end, a test session).</returns>
    public bool ExtendFocus(TimeSpan extra)
    {
        if (!_engine.ExtendFocus(extra))
        {
            return false;
        }

        FocusExtended?.Invoke(this, _engine.State);
        return true;
    }

    /// <summary>Lunch starts during a break: see <see cref="SessionEngine.EndBreakForLunch"/>.</summary>
    /// <returns>False when no break phase is running.</returns>
    public bool EndBreakForLunch()
    {
        return _engine.EndBreakForLunch();
    }

    /// <summary>Input was seen while stepped away (or lunch holds the away again): see <see cref="SessionEngine.SetAwayAtDesk"/>.</summary>
    public bool SetAwayAtDesk(bool atDesk)
    {
        return _engine.SetAwayAtDesk(atDesk);
    }

    /// <returns>How long the user was away; null when not away.</returns>
    public TimeSpan? Return()
    {
        return _engine.Return();
    }

    /// <param name="earlyEndReason">The reason typed in the friction dialog, if one was required.</param>
    public void EndSession(string? earlyEndReason)
    {
        if (earlyEndReason is not null)
        {
            LastEarlyEndReason = earlyEndReason;
        }

        SessionState ending = _engine.State;
        _engine.EndSession();
        if (ending.IsActive)
        {
            SessionEnded?.Invoke(this, new SessionEnd(ending, earlyEndReason));
        }
    }

    public void Dispose()
    {
        _timer.Stop();
    }

    private SessionResume? TryResume(SavedSession saved)
    {
        bool restored;
        _sessionZone = FindZone(saved.TimeZoneId);
        IsResuming = true;
        try
        {
            restored = _engine.Restore(saved.Checkpoint);
        }
        finally
        {
            IsResuming = false;
        }

        if (!restored)
        {
            _sessionZone = null;

            // A scheduled block saved before the update (ADR 18) isn't resumed; close it in the history.
            if (saved.Checkpoint.State is { IsActive: true, Mode: SessionMode.Scheduled } scheduled)
            {
                SessionEnded?.Invoke(this, new SessionEnd(scheduled, null));
            }

            return null;
        }

        return HandleGap(saved.LastAliveAt, saved);
    }

    // ADR 60: time off is never focus, and what it does to the timer is the user's setting; a long gap or a new day closes the session
    // at the moment the PC went off, and so does a kept end that passed meanwhile.
    private SessionResume? HandleGap(DateTimeOffset lastAliveAt, SavedSession? saved)
    {
        DateTimeOffset now = Now;
        SessionState session = State;
        TimeSpan gap = now > lastAliveAt ? now - lastAliveAt : TimeSpan.Zero;
        SessionGapOutcome outcome = SessionGapPolicy.Decide(session, lastAliveAt, now, TimeProvider.LocalTimeZone, OffSettings(), _sessionZone);
        if (outcome is SessionGapOutcome.ClosedLongGap or SessionGapOutcome.EndPassed)
        {
            _engine.EndSession();
            SessionEnded?.Invoke(this, new SessionEnd(session, null, lastAliveAt));
            SessionGapHandled?.Invoke(this, new SessionGapReport(gap, outcome, lastAliveAt, session.PhaseEndsAt, saved));
            return null;
        }

        if (!OffSettings().KeepOriginalEnd)
        {
            IsResuming = true;
            try
            {
                _engine.MoveOnBy(gap);
            }
            finally
            {
                IsResuming = false;
            }
        }

        var resume = new SessionResume(session, lastAliveAt, now);
        SessionResumed?.Invoke(this, resume);
        SessionGapHandled?.Invoke(this, new SessionGapReport(gap, outcome, lastAliveAt, session.PhaseEndsAt, saved));
        return resume;
    }

    private static TimeZoneInfo? FindZone(string? id)
    {
        if (id is null)
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    private void CatchUp()
    {
        IsCatchingUp = true;
        try
        {
            _engine.Tick();
        }
        finally
        {
            IsCatchingUp = false;
        }
    }

    /// <summary>
    /// Runs one full tick now, the same body as the timer's: the sleep gap is handled first, then <see cref="Ticked"/> is raised, so
    /// every service re-checks against the current time. Used after waking from sleep.
    /// </summary>
    public void TickNow()
    {
        OnTick(this, EventArgs.Empty);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        // The counter counts sleep, so a jump between ticks means the PC slept with a session running: the same rule as a shutdown.
        // Measured on the counter, not the trusted time, so a network-time correction or a clock nudge that moves the time forward
        // isn't read as time off; the stretch off is that long, up to now.
        DateTimeOffset now = Now;
        long elapsed = _elapsedMilliseconds?.Invoke() ?? 0;
        TimeSpan sinceLastTick = _elapsedMilliseconds is null ? now - _lastTickAt : TimeSpan.FromMilliseconds(elapsed - _lastTickElapsed);
        MoveOnByClockStep(now - _lastTickAt - sinceLastTick);
        if (State.IsRealSession && sinceLastTick >= SessionGapPolicy.ShortGap)
        {
            // Without a counter it is the last tick itself (never subtracted, so a fake clock that never ticked can't overflow).
            HandleGap(_elapsedMilliseconds is null ? _lastTickAt : now - sinceLastTick, null);
            CatchUp();
        }
        else
        {
            _engine.Tick();
        }

        _lastTickAt = now;
        _lastTickElapsed = elapsed;
        Ticked?.Invoke(this, EventArgs.Empty);
    }

    // A forward step of the trusted time between ticks (a network-time correction) never shortens the running session: it moves
    // on by the step, with no notice and without the gap rule. The stepped stretch is logged as time off (an Interrupted/Resumed
    // pair from the last tick), so History never counts it as focus. Small steps and backward steps are left alone.
    private void MoveOnByClockStep(TimeSpan step)
    {
        if (!State.IsRealSession || step <= TrustedClock.JumpTolerance)
        {
            return;
        }

        SessionState session = State;
        IsResuming = true;
        try
        {
            _engine.MoveOnBy(step);
        }
        finally
        {
            IsResuming = false;
        }

        SessionResumed?.Invoke(this, new SessionResume(session, _lastTickAt, _lastTickAt + step));
    }
}
