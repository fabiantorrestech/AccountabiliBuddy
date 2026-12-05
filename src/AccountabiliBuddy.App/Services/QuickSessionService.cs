using AccountabiliBuddy.App.Services.Sync;
using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.App.Views;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Ports;
using AccountabiliBuddy.Core.Storage;
using Avalonia;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// The quick-session popup: opened by the global shortcut, the Start menu shortcut or the tray.
/// Shows a blurred snapshot of the monitor under the cursor with the popup centred on it, starts the chosen
/// session, remembers the choices for next time, and reopens ("start another?") when a session it started
/// finishes on its own. The Session tab uses the same start controls (<see cref="CreateStartControls"/>) and
/// shares the remembered choices. Use from the UI thread only (the hotkey event is marshalled here).
/// </summary>
public sealed class QuickSessionService
{
    private const string PreferencesKey = "quickSession";
    private const string CountUpDefaultName = "QS - Default";

    // What the default profile was called before it was "QS - Default"; the one made by the app is renamed once.
    private const string OldCountUpDefaultName = "Quick Start";

    private readonly SessionController _sessions;
    private readonly ConfigurationService _configuration;
    private readonly SessionEndFlow _endFlow;
    private readonly IMonitorLocator _monitors;
    private readonly IScreenCapture _screenCapture;
    private readonly IGlobalHotkey _hotkey;
    private readonly SqliteJsonDocumentStore _store;

    private QuickSessionWindow? _window;
    private BlurBackdrop? _backdrop;

    // True while a session started from the popup is running, so its natural end can offer another one.
    private bool _ownsRunningSession;

    /// <summary>
    /// ADR 85, R1: the session live on another device now, or null. The popup then shows it ("Running on Pixel · 32 min left") with
    /// Close alone, since only that device can end it, and the Session tab's start controls grey Start. Set by the app.
    /// </summary>
    public Func<Core.Sync.GroupSessionLive?> LiveElsewhere { get; set; } = static () => null;

    /// <summary>Guided sessions: the checklist the start controls edit before Start; set by the app.</summary>
    public SessionTasksService? Tasks { get; set; }

    public QuickSessionService(
        SessionController sessions,
        ConfigurationService configuration,
        SessionEndFlow endFlow,
        IMonitorLocator monitors,
        IScreenCapture screenCapture,
        IGlobalHotkey hotkey,
        SqliteJsonDocumentStore store)
    {
        _sessions = sessions;
        _configuration = configuration;
        _endFlow = endFlow;
        _monitors = monitors;
        _screenCapture = screenCapture;
        _hotkey = hotkey;
        _store = store;

        _hotkey.Pressed += (_, _) => Dispatcher.UIThread.Post(Toggle);
        _sessions.SessionCompleted += OnSessionCompleted;
        _sessions.StateChanged += (_, state) =>
        {
            if (!state.IsActive)
            {
                // Deferred: the engine raises StateChanged before SessionCompleted, which still needs the flag.
                Dispatcher.UIThread.Post(() => _ownsRunningSession = false);
            }
        };
    }

    public QuickSessionPreferences Preferences { get; private set; } = QuickSessionPreferences.Default;

    /// <summary>The profile "Quick Start with Default" starts: the one chosen in Settings while it exists, else null ("QS - Default", made when missing).</summary>
    public Guid? CountUpProfileId => Preferences.CountUpProfileId is Guid id && _configuration.Current.Profiles.Any(profile => profile.Id == id)
        ? id
        : null;

    public string CountUpProfileName => ProfileOptions.NameOf(_configuration.Current.Profiles, CountUpProfileId) ?? CountUpDefaultName;

    /// <summary>Why the global shortcut is not active, or null when it is.</summary>
    public string? HotkeyError { get; private set; }

    /// <summary>Loads saved choices and registers the shortcut. Called once at startup.</summary>
    public void LoadBlocking()
    {
        try
        {
            Preferences = Task.Run(() => _store.LoadAsync<QuickSessionPreferences>(PreferencesKey)).GetAwaiter().GetResult()
                ?? QuickSessionPreferences.Default;
        }
        catch (Exception ex) when (ex is SqliteException or System.Text.Json.JsonException)
        {
            Preferences = QuickSessionPreferences.Default;
        }

        RegisterHotkey(Preferences.Hotkey);
    }

    /// <returns>Null on success, otherwise why the shortcut could not be used (the previous one stays active).</returns>
    public async Task<string?> ChangeHotkeyAsync(string text)
    {
        if (!HotkeyChord.TryParse(text, out HotkeyChord? chord, out string? parseError))
        {
            return parseError;
        }

        if (!_hotkey.TryRegister(chord, out string? registerError))
        {
            RegisterHotkey(Preferences.Hotkey); // Put the old one back.
            return registerError;
        }

        HotkeyError = null;
        Preferences = Preferences with { Hotkey = chord.ToString() };
        await SavePreferencesAsync();
        HotkeyChanged?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>Raised when the shortcut changed (the tray's "Quick session…" item shows it).</summary>
    public event EventHandler? HotkeyChanged;

    public void Show()
    {
        Show(sessionCompleted: false);
    }

    /// <summary>Start controls for the Session tab, with the last choices; Start starts the session there.</summary>
    public QuickSessionViewModel CreateStartControls()
    {
        var viewModel = new QuickSessionViewModel(
            _configuration.Current.Profiles, Preferences, sessionCompleted: false, runningSessionText: null, _sessions.TimeProvider)
        {
            BlockedText = BlockedText(),
        };
        viewModel.StartRequested += async (_, _) => await StartAsync(viewModel, fromPopup: false);
        viewModel.Checklist = Tasks is null ? null : new ChecklistViewModel(Tasks, ChecklistMode.Draft, _sessions.TimeProvider);
        HookQuickStart(viewModel);
        return viewModel;
    }

    /// <summary>Shortcut pressed: open the popup, or close it if it is already open.</summary>
    public void Toggle()
    {
        if (_window is not null)
        {
            CloseAll();
        }
        else
        {
            Show();
        }
    }

    private void Show(bool sessionCompleted)
    {
        if (_window is not null)
        {
            _window.Activate();
            return;
        }

        string monitorId = _monitors.FindMonitorUnderCursor();
        MonitorArea? area = _monitors.Find(monitorId);
        if (area is null)
        {
            return;
        }

        QuickSessionViewModel viewModel = CreatePopupViewModel(sessionCompleted);

        // Snapshot first, so the backdrop shows the screen as it was, not with our windows on it.
        _backdrop = new BlurBackdrop();
        _backdrop.SetSnapshot(_screenCapture.Capture(area.Bounds));
        _backdrop.Dismissed += (_, _) => CloseAll();
        MonitorPlacement.Cover(_backdrop, area);

        _window = new QuickSessionWindow { DataContext = viewModel };
        _window.Closed += (_, _) => viewModel.Dispose();
        _window.FocusLost += (_, _) => CloseAll();
        MonitorPlacement.Center(_window, area);

        _backdrop.Show();
        _window.Show();
    }

    /// <summary>
    /// The popup's view model: the start controls, or, while a session runs here, its status with End, or, while one is live on another
    /// device (ADR 85), "Running on Pixel · 32 min left" with Close alone (only that device can end it).
    /// </summary>
    public QuickSessionViewModel CreatePopupViewModel(bool sessionCompleted)
    {
        SessionState state = _sessions.State;
        string? elsewhereText = state.IsActive ? null : BlockedText();
        string? runningText = state.IsActive
            ? $"{SessionStatusFormatter.Title(state, ProfileOptions.NameOf(_configuration.Current.Profiles, state.ProfileId))} · "
              + SessionStatusFormatter.Detail(state, _sessions.Now)
            : elsewhereText;

        var viewModel = new QuickSessionViewModel(
            _configuration.Current.Profiles, Preferences, sessionCompleted, runningText, _sessions.TimeProvider)
        {
            EndSessionText = state.IsTest ? "End test" : "End session…",
            CanEndSession = elsewhereText is null,
        };
        viewModel.StartRequested += async (_, _) => await StartAsync(viewModel, fromPopup: true);
        viewModel.Checklist = Tasks is null ? null : new ChecklistViewModel(Tasks, ChecklistMode.Draft, _sessions.TimeProvider);
        HookQuickStart(viewModel);
        viewModel.EndSessionRequested += async (_, _) =>
        {
            CloseAll();
            await _endFlow.TryEndSessionAsync(owner: null);
        };
        viewModel.CloseRequested += (_, _) => CloseAll();
        return viewModel;
    }

    /// <summary>
    /// The overlay panel's Start: "Quick Start with Default". While a session is live on another device (ADR 85, R1) nothing starts:
    /// the popup opens and says where it runs.
    /// </summary>
    /// <returns>True when a session started.</returns>
    public Task<bool> StartFromOverlayAsync()
    {
        if (_sessions.StartBlockedBy is not null)
        {
            Show();
            return Task.FromResult(false);
        }

        return StartWithDefaultAsync();
    }

    // "Running on Pixel · 32 min left" while another device's session is live (R1), else null.
    private string? BlockedText()
    {
        return LiveElsewhere() is { } live && !_sessions.State.IsActive ? SessionElsewhereText.Running(live, _sessions.Now) : null;
    }

    /// <param name="fromPopup">Only a session started from the popup reopens it ("start another?") when it ends.</param>
    private async Task StartAsync(QuickSessionViewModel viewModel, bool fromPopup)
    {
        if (viewModel.SelectedProfile is not { } profile)
        {
            return;
        }

        // Exact length: a chosen end time ends the session at that time, not on a rounded minute.
        TimeSpan focus = viewModel.FocusLength;
        bool started = viewModel.BreakEnabled
            ? _sessions.StartFocusThenBreak(profile.Id, focus, TimeSpan.FromMinutes(viewModel.WholeBreakMinutes))
            : _sessions.StartManual(profile.Id, focus);

        CloseAll();
        if (!started)
        {
            return;
        }

        _ownsRunningSession = fromPopup;
        Preferences = viewModel.ToPreferences(Preferences.Hotkey) with { CountUpProfileId = Preferences.CountUpProfileId };
        await SavePreferencesAsync();
    }

    /// <summary>"Test session": the profile picked in the start controls for the chosen minutes (1-60), never counted or logged.</summary>
    private async Task StartTestAsync(QuickSessionViewModel viewModel)
    {
        if (viewModel.SelectedProfile is not { } profile)
        {
            return;
        }

        bool started = _sessions.StartTest(profile.Id, viewModel.TestMinutes);
        CloseAll();
        if (!started)
        {
            return;
        }

        // A test never offers "start another" when it ends.
        _ownsRunningSession = false;
        Preferences = Preferences with { TestMinutes = viewModel.TestMinutes };
        await SavePreferencesAsync();
    }

    /// <summary>Raised when the count-up profile was chosen (Settings) or made on first use.</summary>
    public event EventHandler? CountUpProfileChanged;

    /// <summary>Settings: the profile "Quick Start with Default" starts; null = "QS - Default", made when missing.</summary>
    public async Task SetCountUpProfileAsync(Guid? profileId)
    {
        Preferences = Preferences with { CountUpProfileId = profileId };
        await SavePreferencesAsync();
        CountUpProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The remembered focus length (last Start): what the Quick Starts run for when no start panel chose one.</summary>
    private TimeSpan RememberedLength => ClampedLength(TimeSpan.FromMinutes(Preferences.FocusMinutes));

    // 1 minute to 12 hours, the range a phone or watch may start (RemoteSessionControl.MaxMinutes).
    private static TimeSpan ClampedLength(TimeSpan length) =>
        TimeSpan.FromMinutes(Math.Clamp(length.TotalMinutes, 1, Remote.RemoteSessionControl.MaxMinutes));

    /// <summary>
    /// "Quick Start with Default": the default profile (Settings; "QS - Default" unless another is chosen) for
    /// <paramref name="length"/> (the start panel's chosen length; the remembered one when null or under a minute), so
    /// its on-screen bar counts down.
    /// </summary>
    /// <returns>True when it started (also used by linked devices).</returns>
    public async Task<bool> StartWithDefaultAsync(TimeSpan? length = null)
    {
        CloseAll();
        return await EnsureCountUpProfileAsync() is Guid profileId && _sessions.StartManual(profileId, LengthOrRemembered(length));
    }

    /// <summary>"Quick Start" of a phone or watch: <paramref name="profileId"/> for the remembered focus length.</summary>
    public bool StartQuick(Guid profileId)
    {
        CloseAll();
        return _sessions.StartManual(profileId, RememberedLength);
    }

    /// <summary>"No set end" (start panel, More options; a phone's explicit choice): <paramref name="profileId"/> runs until it is ended; the on-screen bar counts up.</summary>
    public bool StartOpenEnded(Guid profileId)
    {
        CloseAll();
        return _sessions.StartManual(profileId, duration: null);
    }

    /// <summary>"No set end" with the default profile (made on first use), for a phone's explicit choice.</summary>
    public async Task<bool> StartOpenEndedWithDefaultAsync()
    {
        CloseAll();
        return await EnsureCountUpProfileAsync() is Guid profileId && _sessions.StartManual(profileId, duration: null);
    }

    private TimeSpan LengthOrRemembered(TimeSpan? length) =>
        length is TimeSpan chosen && chosen >= TimeSpan.FromMinutes(1) ? ClampedLength(chosen) : RememberedLength;

    /// <summary>
    /// At launch: every install has the default profile. When the saved one is missing, a profile named "Quick Start"
    /// (what the app made before) or "QS - Default" becomes it; only when there's none is "QS - Default" made. "Quick
    /// Start" is renamed "QS - Default" (a name only; its rules stay as they are).
    /// </summary>
    public async Task EnsureDefaultProfileAsync()
    {
        if (_configuration.IsReadOnly)
        {
            return;
        }

        Guid? existing = CountUpProfileId ?? await AdoptOldDefaultAsync();
        if (existing is null)
        {
            await EnsureCountUpProfileAsync();
            return;
        }

        if (_configuration.Current.Profiles.FirstOrDefault(profile => profile.Id == existing) is { Name: OldCountUpDefaultName })
        {
            await _configuration.UpdateAsync(document => document with
            {
                Profiles = document.Profiles.Select(profile => profile.Id == existing ? profile with { Name = CountUpDefaultName } : profile).ToList(),
            });
            CountUpProfileChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The saved default is missing (deleted, or its id changed in a restore or a sync): a profile by the default's old
    // or new name takes its place, so no second default is made.
    private async Task<Guid?> AdoptOldDefaultAsync()
    {
        FocusProfile? named = _configuration.Current.Profiles.FirstOrDefault(profile => profile.Name == OldCountUpDefaultName)
                              ?? _configuration.Current.Profiles.FirstOrDefault(profile => profile.Name == CountUpDefaultName);
        if (named is null)
        {
            return null;
        }

        await SetCountUpProfileAsync(named.Id);
        return named.Id;
    }

    // The start panel's buttons: the default profile for the chosen length, and "No set end" for the profile picked there.
    private void HookQuickStart(QuickSessionViewModel viewModel)
    {
        viewModel.DefaultProfileName = CountUpProfileName;
        viewModel.QuickStartDefaultRequested += async (_, _) => await StartWithDefaultAsync(viewModel.FocusLength);
        viewModel.OpenEndedRequested += (_, profileId) => StartOpenEnded(profileId);
        viewModel.StartTestRequested += async (_, _) => await StartTestAsync(viewModel);
    }

    /// <summary>
    /// The default profile, made when none is chosen: "QS - Default" with sensible starting rules (Windows basics,
    /// Office and chat, developer tools allowed; common distractions blocked). Edit it in Profiles.
    /// </summary>
    private async Task<Guid?> EnsureCountUpProfileAsync()
    {
        if (CountUpProfileId is Guid existing)
        {
            return existing;
        }

        if (_configuration.IsReadOnly)
        {
            return null;
        }

        FocusProfile quickStart = ExampleProfiles.QuickStartDefault(CountUpDefaultName);
        await _configuration.UpdateAsync(document => document with { Profiles = document.Profiles.Append(quickStart).ToList() });
        if (_configuration.Current.Profiles.All(profile => profile.Id != quickStart.Id))
        {
            // Held back (a looser change waiting): nothing to start yet.
            return null;
        }

        await SetCountUpProfileAsync(quickStart.Id);
        return quickStart.Id;
    }

    private void OnSessionCompleted(object? sender, SessionState finished)
    {
        if (_ownsRunningSession && !finished.IsTest)
        {
            _ownsRunningSession = false;
            Show(sessionCompleted: true);
        }
    }

    private void CloseAll()
    {
        QuickSessionWindow? window = _window;
        BlurBackdrop? backdrop = _backdrop;
        _window = null;
        _backdrop = null;
        window?.Close();
        backdrop?.Close();
    }

    private void RegisterHotkey(string text)
    {
        HotkeyChord chord = HotkeyChord.TryParse(text, out HotkeyChord? parsed, out _) ? parsed : HotkeyChord.Default;
        HotkeyError = _hotkey.TryRegister(chord, out string? error) ? null : error;
    }

    private async Task SavePreferencesAsync()
    {
        try
        {
            await _store.SaveAsync(PreferencesKey, Preferences);
        }
        catch (SqliteException)
        {
            // Remembering choices is a convenience; the session itself already started.
        }
    }
}
