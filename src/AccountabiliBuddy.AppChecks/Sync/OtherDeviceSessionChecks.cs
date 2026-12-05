using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.Services.Tasks;
using AccountabiliBuddy.App.Services;
using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.AppChecks.Archive;
using AccountabiliBuddy.AppChecks.Calendar;
using AccountabiliBuddy.AppChecks.Goals;
using AccountabiliBuddy.AppChecks.Labels;
using AccountabiliBuddy.AppChecks.Lunch;
using AccountabiliBuddy.AppChecks.Settings;
using AccountabiliBuddy.AppChecks.Shared;
using AccountabiliBuddy.AppChecks.Shell;
using AccountabiliBuddy.AppChecks.Sync;
using AccountabiliBuddy.AppChecks.Tasks;
using AccountabiliBuddy.AppChecks.TodayPage;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Sync;
using System.Reflection;
using System.Text.RegularExpressions;

namespace AccountabiliBuddy.AppChecks.Sync;

/// <summary>
/// PS4 (PC side of phone-run focus sessions, ADR 85): the PC refuses every real Start while another device's session is live (R1, R2),
/// never refuses a resume, a test session or a session already running, refuses a phone's `start` request when any received file (the
/// sender's own included) has a live session (R5), says "Session on Pixel · 32 min left" in the title bar and "Running on Pixel · 32 min
/// left" on Today and in the popup (R2), brings Start back with the "last heard" line when the phone went quiet (R3), holds the fixed
/// lunch auto-start and the start nudge back, and counts a phone's session through the real deep-work service (R4). Names start with "ps4/".
/// Real services over a temp database (SyncTroubleshootingWorld); reflection only for the private action applier; no network.
/// </summary>
internal static class OtherDeviceSessionChecks
{
    private static readonly string AppRoot = RepoPaths.Root + "/src/AccountabiliBuddy.App/";

    private static readonly DateTimeOffset Now = PhoneSessionFixtures.Now;

    private static string Read(string path) => File.ReadAllText(AppRoot + path);

    // A file received now; each call gets bytes of its own so the very-same-file shortcut never skips it.
    private static async Task AcceptAsync(SyncTroubleshootingWorld w, SyncFile file)
    {
        byte[] sealedBytes = BitConverter.GetBytes(file.Device.WrittenAt.UtcTicks + w.Received.Devices.Count);
        await w.Received.AcceptAsync(file, SyncDeviceCard.MethodRelay, sealedBytes);
    }

    private static SyncFile PhoneRunning(int writtenMinutes, int? endMinutes, int? awayMinutes = null, int? offMinutes = null, params SyncSession[] sessions)
    {
        SyncFile file = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, "Pixel", PhoneSessionFixtures.PhoneA, writtenMinutes, PhoneSessionFixtures.Run(-20, endMinutes, awayMinutes, offMinutes));
        return file with { Sessions = sessions };
    }

    private static SyncFile PcRunning(int writtenMinutes, int? endMinutes) =>
        PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPc, "Work PC", PhoneSessionFixtures.Pc1, writtenMinutes, PhoneSessionFixtures.Run(-20, endMinutes));

    private static SessionController NewSessions(SyncTroubleshootingWorld w, SessionsElsewhere elsewhere)
    {
        return new SessionController(new SessionEngine(w.Clock), w.Config, w.Clock) { LiveElsewhere = () => elsewhere.Live };
    }

    public static async Task RunAsync(Chk check)
    {
        await StartRefusalAsync(check);
        await StartRequestAsync(check);
        await TitleBarAndTodayAsync(check);
        await ScreensAsync(check);
        await CountingAsync(check);
        await LunchAndNudgeAsync(check);
        SourceScans(check);
        TextChecks(check);
    }

    // ---------------------------------------------------------------- R1, R2, R3: Start

    private static async Task StartRefusalAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        var elsewhere = new SessionsElsewhere(w.Received, w.Clock);
        Guid profile = Guid.NewGuid();

        // Nothing live: Start works as before.
        using (SessionController none = NewSessions(w, elsewhere))
        {
            check("ps4/start: nothing live elsewhere: Start works as before", none.StartBlockedBy is null && none.StartManual(profile, TimeSpan.FromMinutes(25)) && none.State.IsActive, "");
        }

        // A live phone session holds all three Start methods back; a test session and putting a saved session back are never held.
        await AcceptAsync(w, PhoneRunning(-1, 30));
        using (SessionController held = NewSessions(w, elsewhere))
        {
            bool manual = held.StartManual(profile, TimeSpan.FromMinutes(25));
            bool pomodoro = held.StartPomodoro(profile, totalCycles: 2);
            bool withBreak = held.StartFocusThenBreak(profile, TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5));
            bool none = !held.State.IsActive;
            check("ps4/start: a live phone session refuses StartManual, StartPomodoro and StartFocusThenBreak (R1)", !manual && !pomodoro && !withBreak && none,
                $"manual {manual} pomodoro {pomodoro} break {withBreak} idle {none}");
            check("ps4/start: the refusal names the device", held.StartBlockedBy is { Name: "Pixel", Kind: SyncDeviceCard.KindPhone }, $"{held.StartBlockedBy}");
            bool test = held.StartTest(profile, 5);
            check("ps4/start: a test session is never held back by another device's session", test && held.State.IsActive && held.State.IsTest, "");
        }

        using (SessionController own = new(new SessionEngine(w.Clock), w.Config, w.Clock))
        {
            own.StartManual(profile, TimeSpan.FromMinutes(40));
            SessionCheckpoint checkpoint = own.CreateCheckpoint();
            using SessionController restarted = NewSessions(w, elsewhere);
            restarted.Start(new SavedSession(checkpoint, w.Clock.Now));
            check("ps4/start: putting a saved session back at launch is not refused while another device runs one", restarted.State.IsActive,
                $"active {restarted.State.IsActive}");
        }

        using (SessionController running = NewSessions(w, elsewhere))
        {
            await w.Received.ForgetAsync(PhoneSessionFixtures.PhoneA);
            bool started = running.StartManual(profile, TimeSpan.FromMinutes(25));
            await AcceptAsync(w, PhoneRunning(-1, 30));
            check("ps4/start: a session already running here is untouched when a phone's arrives (offline double start keeps both, R4)",
                started && running.State.IsActive && running.StartBlockedBy is null, "");
        }

        // The live rule decides: quiet 16 minutes, offSince, a set end that passed.
        await w.Received.ForgetAsync(PhoneSessionFixtures.PhoneA);
        await AcceptAsync(w, PhoneRunning(-1, 30));
        w.Clock.Now = Now.AddMinutes(16);
        using (SessionController quiet = NewSessions(w, elsewhere))
        {
            GroupSessionStale? stale = elsewhere.Stale;
            check("ps4/start: R3 a phone file quiet for 16 minutes brings Start back, with its 'last heard' line",
                quiet.StartManual(profile, TimeSpan.FromMinutes(25)) && stale is { Name: "Pixel" } && stale.LastHeardAt == Now.AddMinutes(-1), $"{stale}");
        }

        w.Clock.Now = Now;
        await w.Received.ForgetAsync(PhoneSessionFixtures.PhoneA);
        await AcceptAsync(w, PhoneRunning(-1, 30, offMinutes: -2));
        using (SessionController off = NewSessions(w, elsewhere))
        {
            check("ps4/start: a phone file with offSince is not live: Start works", off.StartManual(profile, TimeSpan.FromMinutes(25)), "");
        }

        await w.Received.ForgetAsync(PhoneSessionFixtures.PhoneA);
        await AcceptAsync(w, PhoneRunning(-1, -5));
        using (SessionController ended = NewSessions(w, elsewhere))
        {
            check("ps4/start: a phone session past its set end is not live: Start works", ended.StartManual(profile, TimeSpan.FromMinutes(25)), "");
        }

        // A PC file is another device too (ADR 85: any device); the newest-written live one is named.
        await w.Received.ForgetAsync(PhoneSessionFixtures.PhoneA);
        await AcceptAsync(w, PcRunning(-3, 30));
        using (SessionController pc = NewSessions(w, elsewhere))
        {
            check("ps4/start: another PC's live session holds Start back too, named by its device", !pc.StartManual(profile, TimeSpan.FromMinutes(25))
                && pc.StartBlockedBy is { Name: "Work PC", Kind: SyncDeviceCard.KindPc }, $"{pc.StartBlockedBy}");
        }

        await AcceptAsync(w, PhoneRunning(-1, 30));
        check("ps4/start: two live sessions: the newest-written is named", elsewhere.Live is { Name: "Pixel" }, $"{elsewhere.Live}");

        // A removed device's file never holds Start.
        w.Received.IsRemoved = id => id == PhoneSessionFixtures.PhoneA || id == PhoneSessionFixtures.Pc1;
        check("ps4/start: a removed device's live file holds nothing back", elsewhere.Live is null, $"{elsewhere.Live}");
        w.Received.IsRemoved = static _ => false;

        // A watch's file never counts.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneSessionFixtures.FileOf(SyncDeviceCard.KindWatch, "Watch", PhoneSessionFixtures.Watch, -1, PhoneSessionFixtures.Run(-20, 30)));
        check("ps4/start: a watch file is never a session elsewhere", elsewhere.Live is null, "");
        await w.Received.ForgetAllAsync();
    }

    // ---------------------------------------------------------------- R5: a start request

    private static async Task<SyncActionResult> ApplyStartAsync(SyncTroubleshootingWorld w, SyncActionsService service, Guid profileId, int minutes)
    {
        string json = PhoneSessionFixtures.S(new SyncStartRequest(profileId, minutes));
        var action = new SyncAction(Guid.NewGuid(), SyncAction.KindStart, w.Self, null, json, w.Clock.Now);
        MethodInfo apply = typeof(SyncActionsService).GetMethod("ApplyOneAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return await (Task<SyncActionResult>)apply.Invoke(service, [action, "Pixel", PhoneSessionFixtures.PhoneA, w.Clock.Now])!;
    }

    private static async Task StartRequestAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        FocusProfile example = ExampleProfiles.Coding();
        await w.Config.UpdateAsync(document => document with { Profiles = document.Profiles.Append(example).ToList() });
        var elsewhere = new SessionsElsewhere(w.Received, w.Clock);
        SessionController sessions = NewSessions(w, elsewhere);
        var control = new AccountabiliBuddy.App.Services.Remote.RemoteSessionControl(sessions, w.Config, null!);
        var service = new SyncActionsService(w.Docs, w.Received, w.Identity, null!, null!, null!, sessions, control, null!, null!, w.Clock);

        // The sender's own file carries a live phone session (it started its own meanwhile): refused.
        await AcceptAsync(w, PhoneRunning(-1, 30));
        SyncActionResult fromSender = await ApplyStartAsync(w, service, example.Id, 25);
        check("ps4/r5: a start request is refused while the sender's own file carries a live session, naming it",
            fromSender is { Ok: false, Status: SyncActionStatus.Refused, Message: "A session is running on Pixel." } && !sessions.State.IsActive,
            $"{fromSender}");

        // Another device's live session refuses it too.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PcRunning(-3, 30));
        SyncActionResult fromOther = await ApplyStartAsync(w, service, example.Id, 25);
        check("ps4/r5: a start request is refused while another device has a live session", fromOther is { Ok: false, Status: SyncActionStatus.Refused, Message: "A session is running on Work PC." }
            && !sessions.State.IsActive, $"{fromOther}");

        // A quiet file does not refuse it, and with nothing live it starts as before.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneRunning(-1, 30));
        w.Clock.Now = Now.AddMinutes(16);
        SyncActionResult quiet = await ApplyStartAsync(w, service, example.Id, 25);
        check("ps4/r5: a phone file quiet for 16 minutes does not refuse the request: it starts", quiet is { Ok: true, Status: SyncActionStatus.Applied } && sessions.State.IsActive, $"{quiet}");

        // R5 stands on its own: with a controller that knows nothing of other devices (nothing wired) the service's own check still refuses.
        sessions.Dispose();
        w.Clock.Now = Now;
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneRunning(-1, 30));
        var bare = new SessionController(new SessionEngine(w.Clock), w.Config, w.Clock);
        var bareService = new SyncActionsService(w.Docs, w.Received, w.Identity, null!, null!, null!, bare,
            new AccountabiliBuddy.App.Services.Remote.RemoteSessionControl(bare, w.Config, null!), null!, null!, w.Clock);
        SyncActionResult standalone = await ApplyStartAsync(w, bareService, example.Id, 25);
        check("ps4/r5: the service's own check refuses the request even where the controller is not wired (the sender's file, named)",
            standalone is { Ok: false, Status: SyncActionStatus.Refused, Message: "A session is running on Pixel." } && !bare.State.IsActive, $"{standalone}");
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PcRunning(-3, 30));
        SyncActionResult standaloneOther = await ApplyStartAsync(w, bareService, example.Id, 25);
        check("ps4/r5: ...and another device's file", standaloneOther is { Ok: false, Status: SyncActionStatus.Refused, Message: "A session is running on Work PC." } && !bare.State.IsActive, $"{standaloneOther}");
        await w.Received.ForgetAllAsync();
        SyncActionResult freeStart = await ApplyStartAsync(w, bareService, example.Id, 25);
        check("ps4/r5: ...and with nothing live it starts", freeStart is { Ok: true } && bare.State.IsActive, $"{freeStart}");
        bare.Dispose();

        // The control itself refuses a Quick Start path while a session is live, with the same words.
        sessions.Dispose();
        w.Clock.Now = Now;
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneRunning(-1, 30));
        SessionController second = NewSessions(w, elsewhere);
        var secondControl = new AccountabiliBuddy.App.Services.Remote.RemoteSessionControl(second, w.Config, null!);
        check("ps4/r5: RemoteSessionControl.Start also refuses with 'A session is running on Pixel.'", secondControl.Start(example.Id, 25) == "A session is running on Pixel." && !second.State.IsActive, "");
        check("ps4/r5: RemoteSessionControl.StartOpenEnded also refuses", secondControl.StartOpenEnded(example.Id) == "A session is running on Pixel.", "");
        second.Dispose();
    }

    // ---------------------------------------------------------------- R2, R3, R6: title bar, Today, popup

    private static async Task TitleBarAndTodayAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        var elsewhere = new SessionsElsewhere(w.Received, w.Clock);
        SessionController sessions = NewSessions(w, elsewhere);
        var stepAway = new StepAwayService(sessions, new NoIdleDetector(), new NoCursorPosition(), new NoGlobalHotkey(), w.Docs, w.Clock);
        stepAway.LoadBlocking();
        int opened = 0, ended = 0;
        var layout = new SessionLayoutService(sessions, w.Clock);
        var control = new SessionControlViewModel(sessions, stepAway, layout, () => opened++, () => { ended++; return Task.CompletedTask; })
        {
            LiveElsewhere = () => elsewhere.Live,
            StaleElsewhere = () => elsewhere.Stale,
        };
        check("ps4/bar: nothing live: the title bar offers Start", control.State == SessionControlState.Idle && control.IsIdle && !control.IsElsewhere
            && control.StartTip == "Start a session (Ctrl+Shift+S)", control.State.ToString());

        await AcceptAsync(w, PhoneRunning(-1, 30));
        control.Refresh();
        check("ps4/bar: a live phone session: 'Session on Pixel · 30 min left', tooltip 'Only Pixel can end it', not Start",
            control.State == SessionControlState.Elsewhere && control.IsElsewhere && !control.IsIdle && !control.IsRunningOrAway && !control.ForcesOpen
            && control.ElsewhereTitle == "Pixel" && control.ElsewhereLabel == "Session on Pixel · 30 min left" && control.ElsewhereDetail == "30 min left" && control.ElsewhereTip == "Only Pixel can end it",
            $"{control.State} '{control.ElsewhereTitle}' '{control.ElsewhereDetail}' '{control.ElsewhereTip}'");
        control.StartCommand.Execute(null);
        check("ps4/bar: Start (Ctrl+Shift+S) still opens the start controls, which say a session is running (no escape, no new start)", opened == 1 && !sessions.State.IsActive, $"opened {opened}");
        check("ps4/bar: the Session menu has nothing to end for another device's session (no PC control of it, R6)", control.MenuEntries().Count == 0 && ended == 0,
            $"{control.MenuEntries().Count}");

        w.Clock.Now = Now.AddMinutes(10);
        control.Refresh();
        check("ps4/bar: the time left counts down with the PC's own clock", control.ElsewhereDetail == "20 min left", control.ElsewhereDetail);

        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneRunning(-1, null));
        control.Refresh();
        check("ps4/bar: no set end: 'no set end'", control.IsElsewhere && control.ElsewhereDetail == "no set end", control.ElsewhereDetail);

        await w.Received.ForgetAllAsync();
        w.Clock.Now = Now;
        await AcceptAsync(w, PhoneRunning(-1, 30, awayMinutes: -4));
        control.Refresh();
        check("ps4/bar: paused (4 minutes so far): the end moves on by the pause, '34 min left · paused'",
            control.IsElsewhere && control.ElsewhereDetail.EndsWith("· paused", StringComparison.Ordinal) && control.ElsewhereDetail.StartsWith("34 min left", StringComparison.Ordinal),
            control.ElsewhereDetail);

        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PcRunning(-1, 30));
        control.Refresh();
        check("ps4/bar: another PC's session reads the same way ('Session on Work PC')", control.IsElsewhere && control.ElsewhereTitle == "Work PC" && control.ElsewhereLabel.StartsWith("Session on Work PC", StringComparison.Ordinal)
            && control.ElsewhereIcon == Material.Icons.MaterialIconKind.Laptop && control.ElsewhereTip == "Only Work PC can end it", control.ElsewhereTitle);

        // S2: a session that ran out here leaves "Ended" up with no time limit; the other device's live session still shows first.
        await w.Received.ForgetAllAsync();
        w.Clock.Now = Now;
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(5));
        w.Clock.Now = Now.AddMinutes(6);
        typeof(SessionController).GetMethod("OnTick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(sessions, [null, EventArgs.Empty]);
        control.Refresh();
        bool endedShown = control.State == SessionControlState.Ended && layout.EndedAt is not null;
        await AcceptAsync(w, PhoneRunning(-1 + 6, 40));
        control.Refresh();
        check("ps4/bar: S2 an 'Ended' pill left over from this PC's own session never hides another device's live session",
            endedShown && layout.EndedAt is not null && control.State == SessionControlState.Elsewhere && control.IsElsewhere, $"ended shown {endedShown}, then {control.State}");
        await w.Received.ForgetAllAsync();
        control.Refresh();
        check("ps4/bar: ...and with nothing live it is the 'Ended' pill again", control.State == SessionControlState.Ended, control.State.ToString());
        layout.SwitchNow();
        w.Clock.Now = Now;

        // R3: it goes quiet: Start comes back with the muted line.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, PhoneRunning(-1, 30));
        w.Clock.Now = Now.AddMinutes(16);
        control.Refresh();
        check("ps4/bar: R3 quiet for 16 minutes: Start is back and its tooltip gets \"Pixel's session last heard from 2:59 PM\"",
            control.IsIdle && control.StartTip == "Start a session (Ctrl+Shift+S)\nPixel's session last heard from 2:59 PM", control.StartTip.Replace('\n', '|'));

        // A session of this PC's own wins over what another device runs (offline double start).
        w.Clock.Now = Now;
        await w.Received.ForgetAllAsync();
        sessions.StartManual(Guid.NewGuid(), TimeSpan.FromMinutes(30));
        await AcceptAsync(w, PhoneRunning(-1, 30));
        control.Refresh();
        check("ps4/bar: this PC's own running session is shown as itself, even while a phone runs one (both kept)", control.State == SessionControlState.Running && !control.IsElsewhere,
            control.State.ToString());
        sessions.Dispose();

        // The quick-session popup's view model: Start, Quick Start and No set end are greyed; a test session is not.
        var preferences = QuickSessionPreferences.Default;
        FocusProfile profile = ExampleProfiles.Coding();
        var blocked = new QuickSessionViewModel([profile], preferences, sessionCompleted: false, runningSessionText: null, w.Clock) { BlockedText = "Running on Pixel · 30 min left" };
        var open = new QuickSessionViewModel([profile], preferences, sessionCompleted: false, runningSessionText: null, w.Clock);
        check("ps4/popup: BlockedText greys Start, Quick Start with Default and No set end; Test session stays available",
            !blocked.StartCommand.CanExecute(null) && !blocked.QuickStartDefaultCommand.CanExecute(null) && !blocked.StartOpenEndedCommand.CanExecute(null)
            && blocked.StartTestCommand.CanExecute(null) && open.StartCommand.CanExecute(null) && open.QuickStartDefaultCommand.CanExecute(null) && open.StartOpenEndedCommand.CanExecute(null),
            $"{blocked.StartCommand.CanExecute(null)} {blocked.StartTestCommand.CanExecute(null)}");
        blocked.BlockedText = null;
        check("ps4/popup: clearing BlockedText brings Start back", blocked.StartCommand.CanExecute(null) && !blocked.IsBlockedElsewhere, "");
        var showing = new QuickSessionViewModel([profile], preferences, false, "Running on Pixel · 30 min left", w.Clock) { CanEndSession = false };
        check("ps4/popup: the popup for another device's session shows its text and offers no End (only that device can end it)",
            showing.IsSessionRunning && showing.Heading == "A session is running" && !showing.CanEndSession && showing.CanChoose == false && !showing.StartCommand.CanExecute(null), showing.Heading);
        blocked.Dispose();
        open.Dispose();
        showing.Dispose();

        string quickSource = Read("Services/QuickSessionService.cs");
        string popupXaml = Read("Views/QuickSessionWindow.axaml");
        check("ps4/popup: the service builds the popup from LiveElsewhere (text + no End) and the Today controls with BlockedText",
            quickSource.Contains("CanEndSession = elsewhereText is null", StringComparison.Ordinal) && quickSource.Contains("BlockedText = BlockedText()", StringComparison.Ordinal)
            && popupXaml.Contains("IsVisible=\"{Binding CanEndSession}\"", StringComparison.Ordinal));
    }

    private sealed class NoMonitors : AccountabiliBuddy.Core.Ports.IMonitorLocator
    {
        public AccountabiliBuddy.Core.Ports.MonitorArea? Find(string monitorId) => null;

        public string FindMonitorUnderCursor() => string.Empty;
    }

    private sealed class NoCapture : AccountabiliBuddy.Core.Ports.IScreenCapture
    {
        public AccountabiliBuddy.Core.Ports.ScreenImage? Capture(AccountabiliBuddy.Core.Ports.PixelBox area) => null;
    }

    // ---------------------------------------------------------------- S3, Q1174: Today, Goals, the overlay Start, the popup, the day's start

    private static async Task ScreensAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        FocusProfile example = ExampleProfiles.Coding();
        await w.Config.UpdateAsync(document => document with { Profiles = document.Profiles.Append(example).ToList() });
        var elsewhere = new SessionsElsewhere(w.Received, w.Clock);
        SessionController sessions = NewSessions(w, elsewhere);
        var protector = new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector();
        var endFlow = new SessionEndFlow(sessions, new ArmedEndService(sessions, w.Docs, protector, (_, _) => { }));
        var unlocks = new UnlockService(sessions, w.Docs);
        unlocks.LoadBlocking();
        var quick = new QuickSessionService(sessions, w.Config, endFlow, new NoMonitors(), new NoCapture(), new NoGlobalHotkey(), w.Docs);
        quick.LiveElsewhere = () => elsewhere.Live;
        var today = new SessionViewModel(sessions, w.Config, endFlow, () => null, new UnlockViewModel(sessions, w.Config, unlocks), quick) { StaleElsewhere = () => elsewhere.Stale };
        void Tick() => typeof(SessionController).GetMethod("OnTick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(sessions, [null, EventArgs.Empty]);

        // Today's start card.
        check("ps4/today: nothing live: the card offers Start (CanStartHere, Start can run), no Running-on line", today.CanStartHere && !today.HasElsewhere
            && today.QuickStart.StartCommand.CanExecute(null) && today.IdleCardLine.StartsWith("Nothing running", StringComparison.Ordinal), today.IdleCardLine);
        await AcceptAsync(w, PhoneRunning(-1, 32));
        Tick();
        check("ps4/today: a live phone session: 'Running on Pixel · 32 min left', Start greyed (card and its controls); a test session stays possible",
            today.HasElsewhere && today.ElsewhereText == "Running on Pixel · 32 min left" && today.ElsewhereName == "Pixel" && today.ElsewhereStatus == "32 min left"
            && !today.CanStartHere && !today.QuickStart.StartCommand.CanExecute(null) && !today.QuickStart.QuickStartDefaultCommand.CanExecute(null)
            && !today.QuickStart.StartOpenEndedCommand.CanExecute(null) && today.QuickStart.StartTestCommand.CanExecute(null), $"{today.ElsewhereText}");
        today.StartOpenEndedCommand.Execute(null);
        check("ps4/today: the card's own No set end command refuses with the same words and starts nothing", today.ErrorMessage == "Running on Pixel · 32 min left" && !sessions.State.IsActive, today.ErrorMessage ?? "null");
        w.Clock.Now = Now.AddMinutes(16);
        Tick();
        check("ps4/today: R3 quiet for 16 minutes: Start is back, with the muted last-heard line", today.CanStartHere && !today.HasElsewhere && today.HasStaleLine
            && today.StaleText == "Pixel's session last heard from 2:59 PM" && today.QuickStart.StartCommand.CanExecute(null), today.StaleText);
        w.Clock.Now = Now;
        await w.Received.ForgetAllAsync();
        Tick();
        check("ps4/today: nothing live again: the line and Start come back, no stale line", today.CanStartHere && !today.HasStaleLine && today.QuickStart.StartCommand.CanExecute(null), "");

        // The popup the shortcut and the tray open, and the overlay panel's Start.
        await AcceptAsync(w, PhoneRunning(-1, 32));
        QuickSessionViewModel popup = quick.CreatePopupViewModel(sessionCompleted: false);
        check("ps4/popup: the real popup builder shows 'Running on Pixel · 32 min left' with no End and no Start",
            popup.IsSessionRunning && popup.RunningSessionText == "Running on Pixel · 32 min left" && !popup.CanEndSession && popup.Heading == "A session is running"
            && !popup.StartCommand.CanExecute(null), popup.RunningSessionText ?? "null");
        popup.Dispose();
        int profilesBefore = w.Config.Current.Profiles.Count;
        bool overlayStarted = await quick.StartFromOverlayAsync();
        check("ps4/overlay: the overlay panel's Start starts nothing while a session is live elsewhere, and does not even make the default profile (it opens the popup instead)",
            !overlayStarted && !sessions.State.IsActive && w.Config.Current.Profiles.Count == profilesBefore, $"{profilesBefore} -> {w.Config.Current.Profiles.Count}");
        await w.Received.ForgetAllAsync();
        QuickSessionViewModel free = quick.CreatePopupViewModel(sessionCompleted: false);
        check("ps4/popup: with nothing live the popup is the start controls again", !free.IsSessionRunning && free.CanEndSession && free.StartCommand.CanExecute(null), "");
        free.Dispose();

        // Goals: the goal menu's Start entry.
        var daily = new GoalService(w.Docs);
        daily.LoadBlocking();
        var goals = new AccountabiliBuddy.App.Services.Goals.GoalsService(w.GoalStore, daily, sessions, w.Clock, () => false, () => false, () => TimeSpan.FromMinutes(10));
        var data = new AccountabiliBuddy.App.Services.Goals.GoalSourceDataService(
            (_, _) => Task.FromResult<IReadOnlyList<SessionRecord>>([]), () => [], _ => null, _ => false, () => false, w.GoalStore, w.Clock);
        await data.ReloadAsync();
        var page = new GoalsViewModel(goals, data, () => false, _ => null)
        {
            SessionRunning = () => sessions.State.IsActive,
            SessionPresets = () => [new GoalSessionPreset(example.Id, example.Name, true)],
            StartPreset = profileId => Task.FromResult<string?>(sessions.StartBlockedBy is { } live ? SessionElsewhereText.Refusal(live) : null),
            RunningElsewhereNote = () => sessions.StartBlockedBy is { } live ? SessionElsewhereText.Running(live, sessions.Now) : null,
        };
        Guid goalId = w.GoalStore.Lists.Goals.First(goal => goal.IsLive).Id;
        TaskMenuEntry StartEntry() => page.GoalMenu(goalId).First(entry => entry.Header == "Start a session");
        TaskMenuEntry free2 = StartEntry();
        check("ps4/goals: with nothing live the goal menu's 'Start a session' offers the presets", free2.Children is { Count: > 0 } && free2.Note is null, $"{free2.Children?.Count} {free2.Note}");
        await AcceptAsync(w, PhoneRunning(-1, 32));
        TaskMenuEntry held = StartEntry();
        check("ps4/goals: a live session elsewhere: the entry says 'Running on Pixel · 32 min left' and offers no presets", held.Note == "Running on Pixel · 32 min left" && (held.Children is null or { Count: 0 }), $"{held.Note}");
        await w.Received.ForgetAllAsync();

        // Q1174 and N1: a live session elsewhere is the day's start; the assistant's card says where it runs when its Start is refused.
        DateTimeOffset ten = LocalAt(10, 0);
        using SyncTroubleshootingWorld n = await SyncTroubleshootingWorld.CreateAsync(ten);
        n.Clock.Now = ten;
        var nElsewhere = new SessionsElsewhere(n.Received, n.Clock);
        SessionController nSessions = NewSessions(n, nElsewhere);
        var nQuick = new QuickSessionService(nSessions, n.Config, new SessionEndFlow(nSessions, new ArmedEndService(nSessions, n.Docs, protector, (_, _) => { })), new NoMonitors(), new NoCapture(), new NoGlobalHotkey(), n.Docs);
        var nDaily = new GoalService(n.Docs);
        nDaily.LoadBlocking();
        var assistant = new StartOfDayAssistant(n.Docs, nDaily, n.Config, null!, nQuick, nSessions);
        var nudge = new StartNudgeService(nSessions, n.Config, new NoIdleDetector(), n.Docs, new StartNudgeCardLog(n.Docs, protector)) { Assistant = assistant, SessionLiveElsewhere = () => nElsewhere.Live is not null };
        DateOnly day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(ten, nSessions.TimeProvider.LocalTimeZone).DateTime);
        nudge.CheckNow();
        check("ps4/day-start: with nothing live a check does not mark the start-of-day assistant done", !assistant.IsDoneOn(day), "");
        SyncFile phone = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, "Pixel", PhoneSessionFixtures.PhoneA, 0, null) with { Running = new SyncRunning("Deep work", ten.AddMinutes(-5), ten.AddMinutes(30), false, null) };
        phone = phone with { Device = phone.Device with { WrittenAt = ten } };
        await AcceptAsync(n, phone);
        nudge.CheckNow();
        check("ps4/day-start: Q1174 a live session on another device counts as the day's start: the assistant is marked done and does not greet mid-session", assistant.IsDoneOn(day), "");

        // The card's constructor needs the whole task list; the refused-start branch needs only its start delegate.
        var card = (StartOfDayCardViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(StartOfDayCardViewModel));
        typeof(StartOfDayCardViewModel).GetField("_start", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(card, new Func<StartOfDayCardViewModel, Task<bool>>(_ => Task.FromResult(false)));
        card.Message = string.Empty;
        card.StartRefusedText = () => nSessions.StartBlockedBy is { } live ? SessionElsewhereText.Refusal(live) : null;
        card.Step = 3;
        await card.PrimaryCommand.ExecuteAsync(null);
        string nudgeSource = Read("Services/StartNudgeService.cs");
        check("ps4/day-start: N1 the assistant card's refused Start says where the session runs (and the nudge wires it)",
            card.Message == "A session is running on Pixel." && nudgeSource.Contains("AssistantCard.StartRefusedText = () => _sessions.StartBlockedBy", StringComparison.Ordinal), card.Message);
    }

    // ---------------------------------------------------------------- R4: counting

    private static async Task CountingAsync(Chk check)
    {
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(Now);
        w.Clock.Zone = PhoneSessionFixtures.Zone;
        w.Clock.Now = Now;
        SessionController sessions = new(new SessionEngine(w.Clock), w.Config, w.Clock);
        var goal = new GoalService(w.Docs);
        goal.LoadBlocking();
        DateTimeOffset At(int hour, int minute) => new(2026, 11, 16, hour, minute, 0, TimeSpan.FromHours(-5));

        SessionRecord Own(DateTimeOffset start, DateTimeOffset end, SessionMode mode = SessionMode.Manual) => new(start, mode, null, end, null, null);

        async Task<(TimeSpan Progress, TimeSpan Unlock, TimeSpan Budget, IReadOnlyList<ReceivedSession> Listed)> Measure(IReadOnlyList<SessionRecord> mine)
        {
            var deep = new DeepWorkService(sessions, goal, () => Task.FromResult(mine), () => ReceivedSessions.Closed(w.Received.Devices, w.Clock.GetUtcNow()), _ => false);
            await deep.ReloadAsync();
            IReadOnlyList<ReceivedSession> listed = ReceivedSessions.In(w.Received.Devices, At(0, 0), At(0, 0).AddDays(1), w.Clock.GetUtcNow(), w.Received.LabelOf);
            var result = (deep.Progress.Focused, deep.UnlockProgress.Focused, deep.FocusedOn(DateOnly.FromDateTime(At(12, 0).Date)), listed);
            deep.Dispose();
            return result;
        }

        SyncSession Done(DateTimeOffset start, DateTimeOffset end, bool added = false) => new(start, end, added ? null : "Deep work", added, null);

        SyncFile Phone(params SyncSession[] done) =>
            PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, "Pixel", PhoneSessionFixtures.PhoneA, -1, null) with { Sessions = done };

        // The earned-time unlock counts a phone file's sessions (no device-kind filter).
        await AcceptAsync(w, Phone(Done(At(10, 0), At(10, 40))));
        var phoneOnly = await Measure([]);
        check("ps4/count: a phone file's session counts in Today's goal, the Budget count and the earned-time unlock (40 min each)",
            phoneOnly.Progress == TimeSpan.FromMinutes(40) && phoneOnly.Unlock == TimeSpan.FromMinutes(40) && phoneOnly.Budget == TimeSpan.FromMinutes(40),
            $"{phoneOnly.Progress} {phoneOnly.Unlock} {phoneOnly.Budget}");
        check("ps4/count: History, Stats and the day bar list it under its device's name", phoneOnly.Listed.Count == 1 && phoneOnly.Listed[0].DeviceName == "Pixel"
            && phoneOnly.Listed[0].Start == At(10, 0) && phoneOnly.Listed[0].End == At(10, 40), string.Join(",", phoneOnly.Listed.Select(item => item.DeviceName)));

        // R4: this PC's 10:20-11:00 and the phone's 10:00-10:40 overlap 20 minutes: 60 minutes once, not 80.
        var overlap = await Measure([Own(At(10, 20), At(11, 0))]);
        check("ps4/count: R4 overlapping minutes across this PC and a phone count once (60, not 80) in the day and the Budget count; the unlock sees the phone only (40)",
            overlap.Progress == TimeSpan.FromMinutes(60) && overlap.Budget == TimeSpan.FromMinutes(60) && overlap.Unlock == TimeSpan.FromMinutes(40),
            $"{overlap.Progress} {overlap.Budget} {overlap.Unlock}");

        // An added-by-hand session on the phone counts in the day, never in the unlock or the Budget.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, Phone(Done(At(9, 0), At(9, 30), added: true)));
        var added = await Measure([]);
        check("ps4/count: a session added by hand counts in the day but not in the unlock or the Budget", added.Progress == TimeSpan.FromMinutes(30)
            && added.Unlock == TimeSpan.Zero && added.Budget == TimeSpan.Zero, $"{added.Progress} {added.Unlock} {added.Budget}");

        // Paused time is never focus: a running phone session paused since 10:40 (its open piece 10:00-) counts to 10:40 only.
        await w.Received.ForgetAllAsync();
        SyncFile paused = PhoneSessionFixtures.FileOf(SyncDeviceCard.KindPhone, "Pixel", PhoneSessionFixtures.PhoneA, -1, PhoneSessionFixtures.Run(-300, -200, awayMinutes: -260));
        paused = paused with { Sessions = [new SyncSession(At(10, 0), null, "Deep work", false, null)] };
        await AcceptAsync(w, paused);
        var pausedCount = await Measure([]);
        check("ps4/count: a phone session paused since 10:00 AM + 40 min counts only up to the pause (paused time is never focus)",
            pausedCount.Progress == TimeSpan.FromMinutes(40) && pausedCount.Unlock == TimeSpan.FromMinutes(40), $"{pausedCount.Progress} {pausedCount.Unlock}");

        // A removed device's sessions stay history: the unlock and the day still read Devices (as before), the listing keeps its name with '(removed)'.
        await w.Received.ForgetAllAsync();
        await AcceptAsync(w, Phone(Done(At(10, 0), At(10, 30))));
        w.Received.IsRemoved = id => id == PhoneSessionFixtures.PhoneA;
        var removed = await Measure([]);
        check("ps4/count: a removed phone's kept session is listed as 'Pixel (removed)'", removed.Listed.Count == 1 && removed.Listed[0].DeviceName == "Pixel (removed)", string.Join(",", removed.Listed.Select(item => item.DeviceName)));
        w.Received.IsRemoved = static _ => false;

        // The readers pass the received devices through with no kind filter (the mutation of a PC-only filter would hide a phone).
        string history = Read("ViewModels/HistoryViewModel.cs");
        string stats = Read("ViewModels/StatsViewModel.cs");
        string dayBar = Read("ViewModels/DayBarViewModel.cs");
        string app = Read("App.axaml.cs");
        check("ps4/count: History, Stats, the day bar and the deep-work wiring read every received device (no PC-only filter)",
            Regex.IsMatch(history, @"ReceivedSessions\.In\(_received\.Devices") && Regex.IsMatch(stats, @"ReceivedSessions\.Closed\(_received\.Devices")
            && Regex.IsMatch(stats, @"ReceivedSessions\.In\(_received\.Devices") && Regex.IsMatch(dayBar, @"ReceivedSessions\.In\(_received\.Devices")
            && app.Contains("ReceivedSessions.Closed(receivedDevices.Devices, time.GetUtcNow())", StringComparison.Ordinal));
        string received = Read("Services/Sync/ReceivedSessions.cs");
        check("ps4/count: ReceivedSessions never filters by device kind", !received.Contains("KindPc", StringComparison.Ordinal) && !received.Contains("KindPhone", StringComparison.Ordinal));
        sessions.Dispose();
    }

    // ---------------------------------------------------------------- the fixed lunch auto-start and the start nudge

    private static DateTimeOffset LocalAt(int hour, int minute)
    {
        var local = new DateTime(2027, 3, 1, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private static async Task<bool> FixedLunchStartsAsync(bool otherDeviceLive)
    {
        DateTimeOffset noon = LocalAt(12, 10);
        using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(noon);
        w.Clock.Now = noon;
        var lunch = new LunchService(w.Sessions, w.Config, w.Docs, (_, _) => { }, () => { }, new NoIdleDetector()) { OtherDeviceSessionRunning = () => otherDeviceLive };
        DayPlan plan = DayPlan.Default;
        Guid lunchCategory = Guid.Parse("8b1f0c52-0003-4c6e-9a51-3f2d7c000003");
        DayTemplate workday = plan.Workday with { Parts = [.. plan.Workday.Parts.Select(part => part.CategoryId == lunchCategory ? part with { AutoStart = true } : part)] };
        await w.Config.UpdateAsync(doc => doc with { DayPlan = plan.WithWorkday(workday) });
        w.Clock.Now = noon + TimeSpan.FromMinutes(110);
        await w.Config.ApplyPendingIfDueAsync(sessionRunning: false);
        w.Clock.Now = noon.AddSeconds(1);
        if (lunch.AutoStartPending is null)
        {
            return false;
        }

        lunch.CheckNow();
        for (int i = 0; i < 30 && lunch.Taken is null; i++)
        {
            await Task.Delay(40);
        }

        return lunch.IsOnLunch;
    }

    private static async Task LunchAndNudgeAsync(Chk check)
    {
        bool control = await FixedLunchStartsAsync(otherDeviceLive: false);
        bool held = await FixedLunchStartsAsync(otherDeviceLive: true);
        check("ps4/lunch: the fixed lunch starts by itself with nothing live elsewhere (the control case)", control, "");
        check("ps4/lunch: the fixed lunch auto-start is held back while another device (PC or phone) runs a session", !held, "");

        // The start nudge goes quiet while a session is live elsewhere: no card, however long the user is present.
        DateTimeOffset ten = LocalAt(10, 0);
        async Task<bool> NudgeCardOpensAsync(bool liveElsewhere)
        {
            using SyncTroubleshootingWorld w = await SyncTroubleshootingWorld.CreateAsync(ten);
            w.Clock.Now = ten;
            var nudge = new StartNudgeService(w.Sessions, w.Config, new NoIdleDetector(), w.Docs, new StartNudgeCardLog(w.Docs, new AccountabiliBuddy.Platform.Windows.Security.DpapiDataProtector())) { SessionLiveElsewhere = () => liveElsewhere };
            for (int minute = 0; minute < 12; minute++)
            {
                w.Clock.Now = ten.AddMinutes(minute);
                nudge.CheckNow();
            }

            return nudge.Card is not null;
        }

        bool quietOpens = await NudgeCardOpensAsync(liveElsewhere: false);
        bool heldOpens = await NudgeCardOpensAsync(liveElsewhere: true);
        check("ps4/nudge: the start nudge card opens in a work window with nothing live elsewhere (the control case)", quietOpens, "");
        check("ps4/nudge: the start nudge stays quiet while a session is live on another device", !heldOpens, "");
    }

    // ---------------------------------------------------------------- scans: every Start path is covered, the wiring is there

    private static void SourceScans(Chk check)
    {
        string controller = Read("Services/SessionController.cs");
        foreach (string method in new[] { "StartManual", "StartPomodoro", "StartFocusThenBreak" })
        {
            Match body = Regex.Match(controller, $@"public bool {method}\([^)]*\)\s*\{{(?<body>.*?)\n    \}}", RegexOptions.Singleline);
            check($"ps4/scan: SessionController.{method} asks StartBlockedBy before it starts", body.Success && body.Groups["body"].Value.Contains("StartBlockedBy is null &&", StringComparison.Ordinal),
                body.Success ? body.Groups["body"].Value.Trim() : "not found");
        }

        Match test = Regex.Match(controller, @"public bool StartTest\([^)]*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        check("ps4/scan: StartTest never asks (a test session is never held back)", test.Success && !test.Groups["body"].Value.Contains("StartBlockedBy", StringComparison.Ordinal), "");
        Match resume = Regex.Match(controller, @"private SessionResume\? TryResume\([^)]*\)\s*\{(?<body>.*?)\n    \}", RegexOptions.Singleline);
        check("ps4/scan: putting a saved session back never asks", resume.Success && !resume.Groups["body"].Value.Contains("StartBlockedBy", StringComparison.Ordinal)
            && !resume.Groups["body"].Value.Contains("LiveElsewhere", StringComparison.Ordinal), "");

        // Every Start entry funnels into those three methods: no code outside the controller starts the engine.
        string appDir = AppRoot;
        var outside = Directory.EnumerateFiles(appDir, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains("\\obj\\", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal) && !path.EndsWith("SessionController.cs", StringComparison.Ordinal))
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"_?engine\.(StartManual|StartPomodoro|StartTest)\(|SessionEngine\b.*\.Start(Manual|Pomodoro)\("))
            .Select(Path.GetFileName)
            .ToList();
        check("ps4/scan: nothing outside SessionController starts the engine (every Start path is one of its three methods)", outside.Count == 0, string.Join(",", outside));

        string app = Read("App.axaml.cs");
        check("ps4/scan: the app wires the controller, the popup, the nudge, the lunch auto-start, the title bar, Today and Goals to the same service",
            app.Contains("_sessions.LiveElsewhere = () => sessionsElsewhere.Live;", StringComparison.Ordinal)
            && app.Contains("_quickSession.LiveElsewhere = () => sessionsElsewhere.Live;", StringComparison.Ordinal)
            && app.Contains("_startNudge!.SessionLiveElsewhere = () => sessionsElsewhere.Live is not null;", StringComparison.Ordinal)
            && app.Contains("_lunch!.OtherDeviceSessionRunning = () => sessionsElsewhere.Live is not null;", StringComparison.Ordinal)
            && app.Contains("LiveElsewhere = () => sessionsElsewhere.Live,", StringComparison.Ordinal) && app.Contains("StaleElsewhere = () => sessionsElsewhere.Stale,", StringComparison.Ordinal)
            && app.Contains("sessionViewModel.StaleElsewhere = () => sessionsElsewhere.Stale;", StringComparison.Ordinal)
            && app.Contains("RunningElsewhereNote = () => _sessions!.StartBlockedBy", StringComparison.Ordinal)
            && app.Contains("_sessions.StartBlockedBy is { } elsewhere ? AccountabiliBuddy.App.Services.Sync.SessionElsewhereText.Refusal(elsewhere)", StringComparison.Ordinal));

        string actions = Read("Services/Sync/SyncActionsService.cs");
        check("ps4/scan: the start request asks every active received file (the sender's own included), not a filtered list",
            actions.Contains("SessionsElsewhere.LiveAmong(_received.Active, now)", StringComparison.Ordinal));
        string elsewhereSource = Read("Services/Sync/SessionsElsewhere.cs");
        check("ps4/scan: SessionsElsewhere reads the active devices of every kind through GroupSessions (the one live rule)",
            elsewhereSource.Contains("GroupSessions.LiveElsewhere(", StringComparison.Ordinal) && elsewhereSource.Contains("_received.Active", StringComparison.Ordinal)
            && !elsewhereSource.Contains("KindPc", StringComparison.Ordinal));

        string todayCard = Read("Views/SessionCardView.axaml");
        string sessionVm = Read("ViewModels/SessionViewModel.cs");
        check("ps4/scan: Today's start card shows the Running-on line, greys Start and shows the muted last-heard line",
            todayCard.Contains("IsEnabled=\"{Binding CanStartHere}\"", StringComparison.Ordinal) && todayCard.Contains("Text=\"{Binding StaleText}\"", StringComparison.Ordinal)
            && todayCard.Contains("Text=\"{Binding ElsewhereName}\"", StringComparison.Ordinal) && todayCard.Contains("Binding ElsewhereStatus", StringComparison.Ordinal) && todayCard.Contains("IsVisible=\"{Binding !HasElsewhere}\"", StringComparison.Ordinal)
            && sessionVm.Contains("SessionElsewhereText.Running(live, _sessions.Now)", StringComparison.Ordinal) && sessionVm.Contains("SessionElsewhereText.LastHeard(", StringComparison.Ordinal));
        string barXaml = Read("Views/SessionControlView.axaml");
        string main = Read("MainWindow.axaml.cs");
        check("ps4/scan: the title bar's Elsewhere pill is not a button (not clickable) and carries the tooltip; Ctrl+Shift+S opens the start controls in that state",
            Regex.IsMatch(barXaml, @"<Border x:Name=""ElsewherePill""[^>]*ToolTip\.Tip=""\{Binding ElsewhereTip\}""") && !Regex.IsMatch(barXaml, @"<Button x:Name=""ElsewherePill""")
            && main.Contains("control.IsIdle || control.IsEnded || control.IsElsewhere", StringComparison.Ordinal)
            && barXaml.Contains("AutomationProperties.Name=\"{Binding ElsewhereLabel}\" Focusable=\"True\" IsTabStop=\"True\"", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- the words

    private static void TextChecks(Chk check)
    {
        DateTimeOffset now = Now;
        GroupSessionLive Live(DateTimeOffset? endsAt, bool paused = false, bool noSetEnd = false, string name = "Pixel", string kind = SyncDeviceCard.KindPhone) =>
            new(PhoneSessionFixtures.PhoneA, name, kind, endsAt, paused, noSetEnd);

        check("ps4/text: 'Running on Pixel · 32 min left' (counts up to the next minute)", SessionElsewhereText.Running(Live(now.AddMinutes(31).AddSeconds(5)), now) == "Running on Pixel · 32 min left",
            SessionElsewhereText.Running(Live(now.AddMinutes(31).AddSeconds(5)), now));
        check("ps4/text: a long device name trims to 14 characters in the line (the card keeps one line); the refusal and the tooltip keep the whole name",
            SessionElsewhereText.Running(Live(now.AddMinutes(32), name: "Fabian's Pixel 9 Pro XL"), now) == "Running on Fabian's Pixe… · 32 min left"
            && SessionElsewhereText.Refusal(Live(now.AddMinutes(32), name: "Fabian's Pixel 9 Pro XL")) == "A session is running on Fabian's Pixel 9 Pro XL."
            && SessionElsewhereText.OnlyCanEnd(Live(now.AddMinutes(32), name: "Fabian's Pixel 9 Pro XL")) == "Only Fabian's Pixel 9 Pro XL can end it",
            SessionElsewhereText.Running(Live(now.AddMinutes(32), name: "Fabian's Pixel 9 Pro XL"), now));
        check("ps4/text: an hour or more reads '1 h 05 min left'", SessionElsewhereText.Detail(Live(now.AddMinutes(65)), now) == "1 h 05 min left", SessionElsewhereText.Detail(Live(now.AddMinutes(65)), now));
        check("ps4/text: paused adds '· paused'", SessionElsewhereText.Running(Live(now.AddMinutes(20), paused: true), now) == "Running on Pixel · 20 min left · paused", "");
        check("ps4/text: no set end reads '· no set end'", SessionElsewhereText.Running(Live(null, noSetEnd: true), now) == "Running on Pixel · no set end"
            && SessionElsewhereText.Running(Live(null, paused: true, noSetEnd: true), now) == "Running on Pixel · no set end · paused", "");
        check("ps4/text: the title bar says 'Session on Pixel · 32 min left'", SessionElsewhereText.OnDevice(Live(now.AddMinutes(32)), now) == "Session on Pixel · 32 min left", "");
        check("ps4/text: 'Only Pixel can end it' and the start request's answer", SessionElsewhereText.OnlyCanEnd(Live(now.AddMinutes(5))) == "Only Pixel can end it"
            && SessionElsewhereText.Refusal(Live(now.AddMinutes(5))) == "A session is running on Pixel.", "");
        var stale = new GroupSessionStale(PhoneSessionFixtures.PhoneA, "Pixel", new DateTimeOffset(2026, 11, 16, 14, 5, 0, TimeSpan.FromHours(-5)));
        check("ps4/text: the R3 line reads \"Pixel's session last heard from 2:05 PM\" (12-hour, in this PC's zone)", SessionElsewhereText.LastHeard(stale, PhoneSessionFixtures.Zone) == "Pixel's session last heard from 2:05 PM",
            SessionElsewhereText.LastHeard(stale, PhoneSessionFixtures.Zone));
        var evening = stale with { LastHeardAt = new DateTimeOffset(2026, 11, 16, 23, 40, 0, TimeSpan.FromHours(-5)) };
        check("ps4/text: a late time is 11:40 PM, never 23:40", SessionElsewhereText.LastHeard(evening, PhoneSessionFixtures.Zone) == "Pixel's session last heard from 11:40 PM", SessionElsewhereText.LastHeard(evening, PhoneSessionFixtures.Zone));
    }
}
