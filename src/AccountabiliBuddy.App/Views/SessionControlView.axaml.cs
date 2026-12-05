using System.ComponentModel;
using AccountabiliBuddy.App.ViewModels;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AccountabiliBuddy.App.Views;

/// <summary>
/// The title bar's session control. The running pill opens its extras (Step away, the end time, the session menu with End) while
/// the pointer is on it, while the keyboard focus is in it (Tab, not a click), while its menu is open, and always while away
/// (I'm back). Motion "Off": it opens at once and the ended target doesn't fade. The hover area is a transparent zone as wide as the
/// open pill (set when it starts opening) and the pointer leaving closes it only after a short wait, so a pill that grows or shrinks
/// under a resting pointer cannot make it open and close in a loop (bug 24).
/// </summary>
public partial class SessionControlView : UserControl
{
    private const string OpenClass = "open";
    private const string FadeClass = "fade";
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(150);

    private Transitions? _extrasTransitions;
    private SessionControlViewModel? _viewModel;
    private bool _pointerOver;
    private bool _keyboardFocus;
    private bool _menuOpen;
    private bool _open;

    // The extras' width when open (what fits in the slot) and the open pill's width, from the last measure.
    private double _extrasTarget;
    private double _openPillWidth;

    // The pointer leaving only closes the pill once it has stayed away for CloseDelay; coming back cancels it.
    private readonly DispatcherTimer _closeTimer = new() { Interval = CloseDelay };

    public SessionControlView()
    {
        InitializeComponent();
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            _pointerOver = false;
            UpdateOpen();
        };
        HoverZone.PointerEntered += (_, _) =>
        {
            _closeTimer.Stop();
            _pointerOver = true;
            UpdateOpen();
        };
        HoverZone.PointerExited += (_, _) =>
        {
            if (_pointerOver)
            {
                _closeTimer.Stop();
                _closeTimer.Start();
            }
        };
        Pill.AddHandler(GotFocusEvent, OnPillGotFocus);
        Pill.AddHandler(LostFocusEvent, OnPillLostFocus);
        _menu.Opened += (_, _) =>
        {
            _menuOpen = true;
            UpdateOpen();
        };
        _menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            UpdateOpen();
        };
    }

    // Round 2 (brief §3.6, §4.2): the Session menu in the shared menu look, one flyout refilled each time it opens (so the title bar's
    // one-pop-up rule can hold it): "Session · ends 1:23 PM", Step away, Pause timer, Side task, Add 10 minutes │ End and mark the rest
    // unfinished │ End session (red, last).
    private readonly TaskMenuFlyout _menu = new() { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };

    /// <summary>The ⋯ session menu, for the title bar's one-pop-up-at-a-time rule.</summary>
    public Avalonia.Controls.Primitives.FlyoutBase? SessionMenu => _menu;

    // The ⋯ after the time: the menu, filled now so it matches the session as it is.
    private void OnMoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        TaskMenus.Fill(_menu, _viewModel.MenuEntries());
        _menu.ShowAt(MoreButton);
        e.Handled = true;
    }

    // Owner 2026-11-27 ("cemented"): the control is a fixed slot of the title bar (TitleBarLayout gives it a width that depends on the
    // window's width only) and always takes that whole width, so Start session, the running pill, Ended or another device's session
    // never moves the noise control, the menu or the back / forward arrows; the part of the slot a state doesn't use is left empty
    // (and drags the window). Its content is right-aligned. The running pill's extras (Step away, the end time) open to the left of the
    // ring into the slot's free room, so opening them moves nothing and they are hit-tested as this control's buttons. In a slot too
    // narrow for them, the end time is left out, then Step away too: each shows whole or not at all, never trimmed (owner 2026-11-27;
    // the ⋯ menu has both). In a slot too narrow even for the ring, the time and the ⋯, the muted words after the time trim.

    // The open style's MaxWidth on Border#Extras (SessionControlView.axaml).
    private const double ExtrasOpenMaxWidth = 360;

    protected override Size MeasureOverride(Size availableSize)
    {
        bool bounded = !double.IsInfinity(availableSize.Width);
        // The Elsewhere pill never asks for more than it is given: its device name trims instead (the time and the dot stay).
        ElsewherePill.MaxWidth = ElsewherePill.IsVisible && bounded ? Math.Max(0, availableSize.Width) : double.PositiveInfinity;
        Size full = base.MeasureOverride(new Size(double.PositiveInfinity, availableSize.Height));

        // The extras' natural width is read from their row, which measures its children unconstrained whatever width it is given
        // (closed, the Border's MaxWidth is 0); the part always shown is the pill without the extras' current width. Both widths come
        // from the same measure, and none of this depends on how far the extras' animation has got.
        bool pillShown = HoverZone.IsVisible;
        double shownExtras = pillShown ? Extras.DesiredSize.Width : 0;
        double resting = (pillShown ? Pill.DesiredSize.Width : full.Width) - shownExtras;
        double naturalExtras = pillShown ? Math.Min(ExtrasRow.NaturalWidth, ExtrasOpenMaxWidth) : 0;
        double room = bounded ? availableSize.Width : Math.Max(full.Width, resting + naturalExtras);
        double free = room - resting;
        double stepAway = Math.Min(StepAwayPill.DesiredSize.Width, naturalExtras);
        double openExtras = !pillShown ? 0
            : free >= naturalExtras - 0.5 ? naturalExtras
            : free >= stepAway ? stepAway
            : 0;

        // The extras' row is given exactly what fits (its natural width, or less: the end time drops out (HideBelow), or the row is
        // nothing; never a trimmed "ends …"), so it does not re-flow while the Border around it animates its MaxWidth to that width.
        // Written only when the room or the content changes.
        double rowWidth = pillShown ? openExtras : double.NaN;
        if (!SameWidth(ExtrasRow.Width, rowWidth))
        {
            ExtrasRow.Width = rowWidth;
        }

        if (!SameWidth(_extrasTarget, openExtras) || !SameWidth(_openPillWidth, resting + openExtras))
        {
            _extrasTarget = openExtras;
            _openPillWidth = resting + openExtras;
            ApplyOpenSize();
        }

        Size given = base.MeasureOverride(new Size(room, availableSize.Height));
        return new Size(room, given.Height);
    }

    private static bool SameWidth(double a, double b) =>
        (double.IsNaN(a) && double.IsNaN(b)) || Math.Abs(a - b) < 0.5;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as SessionControlViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateOpen();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyMotion();
        Services.Motion.SpeedChanged += OnMotionChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Services.Motion.SpeedChanged -= OnMotionChanged;
        _closeTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnMotionChanged(object? sender, EventArgs e)
    {
        ApplyMotion();
    }

    private void ApplyMotion()
    {
        _extrasTransitions = Services.Motion.Gate(Extras, _extrasTransitions);
        EndedTarget.Classes.Set(FadeClass, Services.Motion.Current is not { IsOn: false });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionControlViewModel.ForcesOpen) or nameof(SessionControlViewModel.IsRunningOrAway))
        {
            // The session ended: a hover or a pending close from before must not open the next session's pill at once.
            if (_viewModel is not { IsRunningOrAway: true })
            {
                _closeTimer.Stop();
                _pointerOver = false;
            }

            UpdateOpen();
        }
    }

    // Only keyboard focus opens it: a click leaves the focus on the button, which must not keep End in view after the pointer leaves.
    private void OnPillGotFocus(object? sender, FocusChangedEventArgs e)
    {
        _keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        UpdateOpen();
    }

    private void OnPillLostFocus(object? sender, FocusChangedEventArgs e)
    {
        // Focus moving between the pill's own buttons raises lost then got; read where it ended up once both have run.
        Dispatcher.UIThread.Post(() =>
        {
            if (!Pill.IsKeyboardFocusWithin)
            {
                _keyboardFocus = false;
            }

            UpdateOpen();
        });
    }

    private void UpdateOpen()
    {
        bool open = _viewModel is { IsRunningOrAway: true }
            && (_viewModel.ForcesOpen || _pointerOver || _menuOpen || (_keyboardFocus && Pill.IsKeyboardFocusWithin));
        _open = open;
        Pill.Classes.Set(OpenClass, open);
        ApplyOpenSize();
    }

    // Open: the extras animate to their real width, and the hover zone is as wide as the open pill from this moment, not as the
    // animation gets there. Closed: both go back to nothing extra (the zone is the pill itself).
    private void ApplyOpenSize()
    {
        double extras = _open ? _extrasTarget : 0;
        if (!SameWidth(Extras.MaxWidth, extras))
        {
            Extras.MaxWidth = extras;
        }

        double zone = _open ? _openPillWidth : 0;
        if (!SameWidth(HoverZone.MinWidth, zone))
        {
            HoverZone.MinWidth = zone;
        }
    }
}
