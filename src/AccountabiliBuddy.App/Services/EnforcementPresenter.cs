using AccountabiliBuddy.App.ViewModels;
using AccountabiliBuddy.App.Views;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Engine;
using AccountabiliBuddy.Core.Ports;

namespace AccountabiliBuddy.App.Services;

/// <summary>
/// Turns enforcement decisions into what the user sees: a toast per monitor, a dimmed overlay per monitor,
/// minimize requests, block-page redirects for browser tabs, and one "is this on track?" prompt at a time.
/// Only acts on changes, so it can be called every second. Use from the UI thread only.
/// </summary>
public sealed class EnforcementPresenter
{
    // A minimize or redirect is not repeated for the same window/tab sooner than this, while it is carried out.
    private static readonly TimeSpan ActionRetryInterval = TimeSpan.FromSeconds(2);
    private const int MaxTitleLength = 80;

    // 18d: a reminder card stays this long, then leaves a dot on the overlay.
    private static readonly TimeSpan ReminderLife = TimeSpan.FromSeconds(20);

    private readonly IEnforcer _enforcer;
    private readonly IBrowserActivitySource _browsers;
    private readonly IMonitorLocator _monitors;
    private readonly TimeProvider _timeProvider;

    private readonly Dictionary<string, MonitorPresentation> _presentationByMonitor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastActionByTarget = new(StringComparer.Ordinal);

    // How long after a minimize request the window is checked, and the windows still shown then (PC-SESS-6).
    private static readonly TimeSpan MinimizeCheckDelay = TimeSpan.FromSeconds(1);
    private readonly HashSet<string> _cannotMinimize = new(StringComparer.Ordinal);

    // The reminder toasts still up (ShowReminder, ShowReminderWithAction, ShowWithLater, ShowSessionDone), so sleep can close them.
    private readonly List<NudgeToast> _reminders = new();

    private ClassifyPrompt? _prompt;

    // The stacked prompt (what was opened while planning); while it's open the single prompt waits.
    private ClassifyStackPrompt? _stack;
    private string? _promptSubject;

    public EnforcementPresenter(
        IEnforcer enforcer, IBrowserActivitySource browsers, IMonitorLocator monitors, TimeProvider timeProvider)
    {
        _enforcer = enforcer;
        _browsers = browsers;
        _monitors = monitors;
        _timeProvider = timeProvider;
    }

    /// <summary>Raised with the monitor id when the user asks for time to navigate away from a blocked view.</summary>
    public event EventHandler<string>? RecoveryRequested;

    /// <summary>Raised when what the user drifted to changes: a site or app name (never a window title), or null once they are back on track. The overlay shows it.</summary>
    public event EventHandler<string?>? DriftChanged;

    /// <summary>Where the docked overlay is (physical pixels) and whether it hugs the right: reminder cards rise from it (18d). Null while it is not on screen.</summary>
    public Func<(PixelBox Box, bool AlignRight)?>? OverlayAnchor { get; set; }

    /// <summary>A reminder card went unanswered for 20 s and closed itself: the overlay keeps a dot.</summary>
    public Action? ReminderExpired { get; set; }

    private string? _lastDrift;

    /// <summary>Raised when the user answers the classify prompt.</summary>
    public event EventHandler<ClassifyAnswer>? Answered;

    /// <summary>The profiles ticked from the start in the prompt's "Add exemption" (Profiles tab); set by the app.</summary>
    public Func<IReadOnlySet<Guid>>? PreTickedExemptionProfiles { get; set; }

    /// <param name="profileName">Name of the session's profile, shown on the overlay and prompt.</param>
    /// <param name="sessionDetail">Time left and session type, shown on the overlay.</param>
    /// <param name="otherProfiles">The other profiles, offered by the prompt's "add exemption".</param>
    public void Apply(
        IReadOnlyList<MonitorEnforcement> decisions,
        string profileName,
        string sessionDetail,
        IReadOnlyList<ProfileOption> otherProfiles)
    {
        foreach (MonitorEnforcement decision in decisions)
        {
            ApplyToMonitor(decision, profileName, sessionDetail);
        }

        string? drift = decisions.Where(decision => decision.Action != EnforcementAction.None).Select(DriftLabel).FirstOrDefault();
        if (drift != _lastDrift)
        {
            _lastDrift = drift;
            DriftChanged?.Invoke(this, drift);
        }

        UpdatePrompt(decisions, profileName, otherProfiles);
    }

    /// <summary>Closes everything shown on a monitor that was disconnected.</summary>
    public void ForgetMonitor(string monitorId)
    {
        if (_presentationByMonitor.Remove(monitorId, out MonitorPresentation? presentation))
        {
            CloseToast(presentation);
            CloseOverlay(presentation);
        }
    }

    /// <summary>
    /// Shows a reminder on the monitor under the mouse cursor that stays until dismissed (e.g. bedtime is near). Silent.
    /// </summary>
    public void ShowReminder(string title, string message, Avalonia.Media.IBrush accent)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            return;
        }

        var viewModel = new NudgeToastViewModel(title, message, "Got it", null, staysOpen: false, accent, onLater: null, lifeTime: ReminderLife);
        viewModel.Expired += (_, _) => ReminderExpired?.Invoke();
        var toast = new NudgeToast { DataContext = viewModel };
        PlaceReminder(toast, area);
        ShowTracked(toast);
    }

    /// <summary>The session-done toast (5s): a Met dot, what was done and the goal, 5 seconds, bottom right of the monitor under the cursor.</summary>
    public void ShowSessionDone(string title, string message)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            return;
        }

        var viewModel = new NudgeToastViewModel(title, message, null, null, staysOpen: false, Services.OverlayBrushes.Get("Met"), onLater: null, lifeTime: TimeSpan.FromSeconds(5));
        var toast = new NudgeToast { DataContext = viewModel };
        MonitorPlacement.PlaceInCorner(toast, area, MonitorPlacement.Corner.BottomRight);
        ShowTracked(toast);
    }

    /// <summary>Shows a one-off toast on the monitor under the mouse cursor (e.g. "session resumed").</summary>
    public void ShowNotice(string title, string message)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            return;
        }

        var toast = new NudgeToast { DataContext = new NudgeToastViewModel(title, message, null, null) };
        MonitorPlacement.PlaceInCorner(toast, area, MonitorPlacement.Corner.TopRight);
        toast.Show();
    }

    /// <summary>
    /// Shows a notice with an action on the monitor under the mouse cursor that stays until answered (e.g. the day plan
    /// changed on two devices). <paramref name="onIgnored"/> runs when it's dismissed without the action, or can't be shown.
    /// </summary>
    public void ShowChoice(string title, string message, string actionLabel, Action onAction, Action onIgnored)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            onIgnored();
            return;
        }

        bool acted = false;
        var viewModel = new NudgeToastViewModel(title, message, actionLabel, () =>
        {
            acted = true;
            onAction();
        }, staysOpen: true);
        var toast = new NudgeToast { DataContext = viewModel };
        toast.Closed += (_, _) =>
        {
            if (!acted)
            {
                onIgnored();
            }
        };
        MonitorPlacement.PlaceInCorner(toast, area, MonitorPlacement.Corner.TopRight);
        toast.Show();
    }

    /// <summary>
    /// A reminder with an action and "Later ▾" on the monitor under the mouse cursor (e.g. "Scan today's code to sync
    /// your phone"); it stays until answered. <paramref name="onLater"/> gets the minutes chosen, or null for the default.
    /// </summary>
    public void ShowWithLater(string title, string message, string actionLabel, Action onAction, Action<int?> onLater, Avalonia.Media.IBrush? accent = null)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            return;
        }

        var viewModel = new NudgeToastViewModel(title, message, actionLabel, onAction, staysOpen: false, accent, onLater, ReminderLife);
        viewModel.Expired += (_, _) => ReminderExpired?.Invoke();
        var toast = new NudgeToast { DataContext = viewModel };
        PlaceReminder(toast, area);
        ShowTracked(toast);
    }

    /// <summary>
    /// A reminder with one action on the monitor under the mouse cursor (e.g. "Work ends at 5:00 PM" with "Start shutdown"); it closes
    /// itself after a while, with nothing to answer.
    /// </summary>
    public void ShowReminderWithAction(string title, string message, string actionLabel, Action onAction)
    {
        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor());
        if (area is null)
        {
            return;
        }

        var viewModel = new NudgeToastViewModel(title, message, actionLabel, onAction, staysOpen: false, accent: null, onLater: null, lifeTime: ReminderLife);
        var toast = new NudgeToast { DataContext = viewModel };
        PlaceReminder(toast, area);
        ShowTracked(toast);
    }

    /// <summary>
    /// Closes the reminder toasts still up (they show for 20 s, so one can be left on screen when the computer sleeps and wakes
    /// stale). Each counts as unanswered, as if it had timed out, so the ones that leave a dot on the overlay still do. The
    /// enforcement toasts and the drift overlay belong to the engine and are left alone.
    /// </summary>
    public void CloseReminders()
    {
        foreach (NudgeToast toast in _reminders.ToList())
        {
            (toast.DataContext as NudgeToastViewModel)?.RaiseExpired();
            toast.Close();
        }
    }

    private void ShowTracked(NudgeToast toast)
    {
        _reminders.Add(toast);
        toast.Closed += (_, _) => _reminders.Remove(toast);
        toast.Show();
    }

    public void CloseAll()
    {
        foreach (MonitorPresentation presentation in _presentationByMonitor.Values)
        {
            CloseToast(presentation);
            CloseOverlay(presentation);
        }

        _presentationByMonitor.Clear();
        _cannotMinimize.Clear();
        ClosePrompt();
    }

    private void ApplyToMonitor(MonitorEnforcement decision, string profileName, string sessionDetail)
    {
        if (!_presentationByMonitor.TryGetValue(decision.MonitorId, out MonitorPresentation? presentation))
        {
            presentation = new MonitorPresentation(decision.MonitorId);
            _presentationByMonitor[decision.MonitorId] = presentation;
        }

        EnforcementAction previousAction = presentation.LastAction;
        presentation.LastAction = decision.Action;

        switch (decision.Action)
        {
            case EnforcementAction.None:
                // Back on track: a nudge is no longer relevant, but a "minimized" notice stays until it times out.
                if (presentation.ToastKind == ToastKind.Nudge)
                {
                    CloseToast(presentation);
                }

                CloseOverlay(presentation);
                break;

            case EnforcementAction.Nudge:
                CloseOverlay(presentation);
                if (previousAction == EnforcementAction.None)
                {
                    ShowNudge(presentation, decision, profileName);
                }

                break;

            case EnforcementAction.Overlay:
                if (presentation.ToastKind == ToastKind.Nudge)
                {
                    CloseToast(presentation);
                }

                ShowOrUpdateOverlay(presentation, decision, profileName, sessionDetail);
                break;

            case EnforcementAction.Minimize:
                // A window that stayed up after the last minimize (an elevated app refuses it) stays covered by the overlay, and
                // no "Minimized" notice claims otherwise; the minimize is still retried.
                bool cannotMinimize = _cannotMinimize.Contains(decision.Snapshot.WindowId);
                if (cannotMinimize)
                {
                    ShowOrUpdateOverlay(presentation, decision, profileName, sessionDetail);
                }
                else
                {
                    CloseOverlay(presentation);
                }

                if (RequestMinimize(decision.Snapshot.WindowId) && !cannotMinimize)
                {
                    ShowMinimizedNotice(presentation, decision);
                }

                break;

            case EnforcementAction.RedirectTab:
                CloseOverlay(presentation);
                if (decision.Snapshot.TabId is { } tabId && IsDue(tabId))
                {
                    _ = _browsers.RedirectToBlockPageAsync(tabId, $"Blocked during your {profileName} session.");
                    ShowToast(presentation,
                        new NudgeToastViewModel($"Sent {DescribeTarget(decision)} to the block page", "Back to it.", null, null),
                        ToastKind.Minimized);
                }

                break;
        }
    }

    private void ShowNudge(MonitorPresentation presentation, MonitorEnforcement decision, string profileName)
    {
        string target = DescribeTarget(decision);
        string message = decision.Scope == BlockScope.App
            ? $"{target} isn't part of this session."
            : BrowserWithoutPrivateAccess.IsRule(decision.MatchedRule)
                ? $"{target} can't be used during focus until AccountabiliBuddy is allowed in its private windows."
            : UnseenBrowserWindow.IsRule(decision.MatchedRule)
                ? $"AccountabiliBuddy can't see this browser window (private window, or a profile without the extension): {target}"
                : UnknownActivity.IsRule(decision.MatchedRule)
                    ? $"Is {target} on track? Answer the question in the corner."
                    : $"This view isn't part of this session: {target}";

        // Minimizing is the quick way back for a whole-app block; for a view the user navigates away themselves.
        NudgeToastViewModel viewModel = decision.Scope == BlockScope.App
            ? new NudgeToastViewModel($"Off track · {profileName}", message, "Back to work",
                () => MinimizeNow(decision.Snapshot.WindowId))
            : new NudgeToastViewModel($"Off track · {profileName}", message, actionLabel: null, onAction: null);

        ShowToast(presentation, viewModel, ToastKind.Nudge);
    }

    private void ShowMinimizedNotice(MonitorPresentation presentation, MonitorEnforcement decision)
    {
        string target = DescribeTarget(decision);
        NudgeToastViewModel viewModel = decision.IsRepeatOffense
            ? new NudgeToastViewModel(
                $"{target} is blocked until your next break",
                "Minimized again.",
                actionLabel: null,
                onAction: null)
            : new NudgeToastViewModel(
                $"Minimized {target}",
                "Reopening it before your next break minimizes it right away.",
                actionLabel: null,
                onAction: null);

        ShowToast(presentation, viewModel, ToastKind.Minimized);
    }

    private void ShowToast(MonitorPresentation presentation, NudgeToastViewModel viewModel, ToastKind kind)
    {
        CloseToast(presentation);

        MonitorArea? area = _monitors.Find(presentation.MonitorId);
        if (area is null)
        {
            return;
        }

        var toast = new NudgeToast { DataContext = viewModel };
        MonitorPlacement.PlaceInCorner(toast, area, MonitorPlacement.Corner.BottomRight);
        toast.Closed += (_, _) =>
        {
            // The toast may close itself (timeout or button); forget it only if it is still the current one.
            if (presentation.Toast == toast)
            {
                presentation.Toast = null;
                presentation.ToastKind = ToastKind.None;
            }
        };

        presentation.Toast = toast;
        presentation.ToastKind = kind;
        toast.Show();
    }

    private void ShowOrUpdateOverlay(
        MonitorPresentation presentation, MonitorEnforcement decision, string profileName, string sessionDetail)
    {
        if (presentation.Overlay is null)
        {
            MonitorArea? area = _monitors.Find(presentation.MonitorId);
            if (area is null)
            {
                return;
            }

            presentation.OverlayViewModel = new DriftOverlayViewModel();
            var overlay = new DriftOverlay { DataContext = presentation.OverlayViewModel };
            MonitorPlacement.Cover(overlay, area);
            presentation.Overlay = overlay;
            overlay.Show();

            // The overlay would cover the classify prompt; keep the prompt on top so it can still be answered.
            BringPromptToFront();
        }

        DriftOverlayViewModel viewModel = presentation.OverlayViewModel!;
        viewModel.Title = $"This isn't {profileName}.";
        viewModel.NextStepText = decision.Scope == BlockScope.View ? "3 · Close tab" : "3 · Minimize";
        viewModel.Target = DescribeTarget(decision);
        viewModel.SessionDetail = $"{profileName} · {sessionDetail}";
        // Kept for as long as this overlay stays open, even once normal drift timing catches up.
        if (decision.IsRepeatOffense)
        {
            viewModel.Hint = "You were already warned about this earlier in this focus block.";
        }
        else if (BrowserWithoutPrivateAccess.IsRule(decision.MatchedRule))
        {
            viewModel.Hint = "Allow AccountabiliBuddy in this browser's private windows (its extensions page stays usable): "
                             + "open the extensions page, choose AccountabiliBuddy → Details, and allow it in private windows.";
        }
        else if (UnseenBrowserWindow.IsRule(decision.MatchedRule))
        {
            viewModel.Hint = "AccountabiliBuddy can't see what this browser window shows. Allow the extension in private "
                             + "windows (Settings › Setup), or use a window it can see.";
        }
        else if (UnknownActivity.IsRule(decision.MatchedRule))
        {
            viewModel.Hint = "This hasn't been classified yet. Answer the question in the corner: on track (with a reason) "
                             + "or distracting.";
        }

        string windowId = decision.Snapshot.WindowId;
        if (decision.Scope == BlockScope.View)
        {
            int seconds = (int)EnforcementEngine.RecoveryWindow.TotalSeconds;
            viewModel.SetActions(
                $"Navigate away ({seconds} s)",
                () => RecoveryRequested?.Invoke(this, presentation.MonitorId),
                "Minimize app",
                () => MinimizeNow(windowId));
        }
        else
        {
            viewModel.SetActions("Back to work", () => MinimizeNow(windowId), null, null);
        }
    }

    /// <summary>
    /// Planning is over: every unknown seen meanwhile in one window (redesign phase 2). Its answers are raised through
    /// <see cref="Answered"/> one by one; rows left unanswered are asked about one by one later.
    /// </summary>
    public void ShowStack(string profileName, Guid profileId, IReadOnlyList<ActivitySnapshot> unknowns, IReadOnlyList<ProfileOption> otherProfiles)
    {
        if (unknowns.Count == 0 || _stack is not null)
        {
            return;
        }

        MonitorArea? area = _monitors.Find(_monitors.FindMonitorUnderCursor()) ?? _monitors.Find(unknowns[0].MonitorId);
        if (area is null)
        {
            return;
        }

        ClosePrompt();
        var viewModel = new ClassifyStackViewModel(profileName, unknowns, otherProfiles, PreTickedExemptionProfiles?.Invoke(), profileId);
        var stack = new ClassifyStackPrompt { DataContext = viewModel };
        viewModel.Submitted += (_, answers) =>
        {
            stack.Close();
            foreach (ClassifyAnswer answer in answers)
            {
                Answered?.Invoke(this, answer);
            }
        };
        stack.Closed += (_, _) =>
        {
            if (_stack == stack)
            {
                _stack = null;
            }
        };
        MonitorPlacement.PlaceInCorner(stack, area, MonitorPlacement.Corner.BottomRight);
        _stack = stack;
        stack.Show();
    }

    /// <summary>The session the stack was asked for ended: it goes (its unknowns reach the session review instead).</summary>
    public void CloseStack()
    {
        ClassifyStackPrompt? stack = _stack;
        _stack = null;
        stack?.Close();
    }

    private void UpdatePrompt(
        IReadOnlyList<MonitorEnforcement> decisions, string profileName, IReadOnlyList<ProfileOption> otherProfiles)
    {
        if (_stack is not null)
        {
            return; // One window at a time: the stack settles the planning minutes' unknowns first.
        }

        if (_prompt is not null)
        {
            bool stillNeeded = decisions.Any(decision => decision.NeedsClassification
                && string.Equals(EnforcementEngine.ClassificationSubject(decision.Snapshot), _promptSubject,
                    StringComparison.OrdinalIgnoreCase));
            if (!stillNeeded)
            {
                ClosePrompt();
            }

            return;
        }

        MonitorEnforcement? unknown = decisions.FirstOrDefault(decision => decision.NeedsClassification);
        if (unknown is null)
        {
            return;
        }

        MonitorArea? area = _monitors.Find(unknown.MonitorId);
        if (area is null)
        {
            return;
        }

        ActivitySnapshot asked = unknown.Snapshot;
        var viewModel = new ClassifyPromptViewModel(profileName, asked, otherProfiles, PreTickedExemptionProfiles?.Invoke());
        string subject = viewModel.Subject;
        viewModel.Answered += (_, answer) =>
        {
            ClosePrompt();
            Answered?.Invoke(this, answer);
        };

        var prompt = new ClassifyPrompt { DataContext = viewModel };
        MonitorPlacement.PlaceInCorner(prompt, area, MonitorPlacement.Corner.BottomRight);
        prompt.Closed += (_, _) =>
        {
            // Closed some other way (e.g. Alt+F4): there is no "not now", so it is asked again on the next update.
            if (_prompt == prompt)
            {
                _prompt = null;
                _promptSubject = null;
            }
        };
        _prompt = prompt;
        _promptSubject = subject;
        prompt.Show();
    }

    private void BringPromptToFront()
    {
        if (_prompt is { } prompt)
        {
            // Re-applying Topmost moves the window to the top of the topmost band.
            prompt.Topmost = false;
            prompt.Topmost = true;
        }
    }

    private void ClosePrompt()
    {
        ClassifyPrompt? prompt = _prompt;
        _prompt = null;
        _promptSubject = null;
        prompt?.Close();
    }

    private void MinimizeNow(string windowId)
    {
        _lastActionByTarget[windowId] = _timeProvider.GetUtcNow();
        _ = _enforcer.MinimizeWindowAsync(windowId);
    }

    /// <returns>True if a new minimize request was sent; false if one was sent moments ago.</returns>
    private bool RequestMinimize(string windowId)
    {
        if (!IsDue(windowId))
        {
            return false;
        }

        _ = MinimizeAndCheckAsync(windowId);
        return true;
    }

    // Notes whether the minimize took: a window still shown a moment later (UIPI refuses it for an elevated app) is kept covered.
    private async Task MinimizeAndCheckAsync(string windowId)
    {
        await _enforcer.MinimizeWindowAsync(windowId);
        await Task.Delay(MinimizeCheckDelay);
        if (_enforcer.IsMinimized(windowId))
        {
            _cannotMinimize.Remove(windowId);
        }
        else
        {
            _cannotMinimize.Add(windowId);
        }
    }

    /// <summary>True (and records the attempt) unless the same window or tab was acted on moments ago.</summary>
    private bool IsDue(string targetId)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (_lastActionByTarget.TryGetValue(targetId, out DateTimeOffset last) && now - last < ActionRetryInterval)
        {
            return false;
        }

        // Drop stale entries so the map does not grow over a long session.
        foreach (string staleId in _lastActionByTarget.Where(entry => now - entry.Value >= ActionRetryInterval)
                     .Select(entry => entry.Key).ToList())
        {
            _lastActionByTarget.Remove(staleId);
        }

        _lastActionByTarget[targetId] = now;
        return true;
    }

    private static void CloseToast(MonitorPresentation presentation)
    {
        NudgeToast? toast = presentation.Toast;
        presentation.Toast = null;
        presentation.ToastKind = ToastKind.None;
        toast?.Close();
    }

    private static void CloseOverlay(MonitorPresentation presentation)
    {
        DriftOverlay? overlay = presentation.Overlay;
        presentation.Overlay = null;
        presentation.OverlayViewModel = null;
        overlay?.Close();
    }

    /// <summary>Where a reminder card goes: rising from the docked overlay, else the bottom right of the monitor.</summary>
    private void PlaceReminder(NudgeToast toast, MonitorArea area)
    {
        if (OverlayAnchor?.Invoke() is { } anchor)
        {
            MonitorPlacement.PlaceAbove(toast, anchor.Box, anchor.AlignRight);
            return;
        }

        MonitorPlacement.PlaceInCorner(toast, area, MonitorPlacement.Corner.BottomRight);
    }

    /// <summary>What the overlay says the user drifted to: a site or an app, never a window title.</summary>
    private static string DriftLabel(MonitorEnforcement decision)
    {
        ActivitySnapshot snapshot = decision.Snapshot;
        return decision.Scope == BlockScope.View && snapshot.Url is not null ? UrlNormalizer.GetHost(snapshot.Url) ?? snapshot.ProcessName : snapshot.ProcessName;
    }

    private static string DescribeTarget(MonitorEnforcement decision)
    {
        ActivitySnapshot snapshot = decision.Snapshot;
        if (decision.Scope == BlockScope.View && snapshot.Url is not null)
        {
            string site = UrlNormalizer.GetHost(snapshot.Url) ?? snapshot.Url;
            return snapshot.Channel is null ? site : $"{site} · {snapshot.Channel}";
        }

        if (decision.Scope != BlockScope.View || string.IsNullOrWhiteSpace(snapshot.WindowTitle))
        {
            return snapshot.ProcessName;
        }

        string title = snapshot.WindowTitle.Length > MaxTitleLength
            ? snapshot.WindowTitle[..MaxTitleLength] + "…"
            : snapshot.WindowTitle;
        return $"{snapshot.ProcessName} · {title}";
    }

    private enum ToastKind
    {
        None,
        Nudge,
        Minimized,
    }

    /// <summary>What is currently shown on one monitor.</summary>
    private sealed class MonitorPresentation(string monitorId)
    {
        public string MonitorId { get; } = monitorId;

        public EnforcementAction LastAction { get; set; } = EnforcementAction.None;

        public NudgeToast? Toast { get; set; }

        public ToastKind ToastKind { get; set; } = ToastKind.None;

        public DriftOverlay? Overlay { get; set; }

        public DriftOverlayViewModel? OverlayViewModel { get; set; }
    }
}
