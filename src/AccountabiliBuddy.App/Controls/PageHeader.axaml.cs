using AccountabiliBuddy.App.Services;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;

namespace AccountabiliBuddy.App.Controls;

/// <summary>
/// The shared page header (round 2, brief §3.3; Tasks redesign 4a): <see cref="Title"/> and <see cref="Date"/>, then at the right the
/// page's <see cref="Search"/> (if any), its own controls (<see cref="Actions"/>) and the bordered Options (tune) button, on one line
/// (<see cref="PageHeaderRow"/>: the date shortens first, then the search narrows). A click on Options raises <see cref="OptionsRequested"/>; the page
/// opens its Options menu under <see cref="OptionsAnchor"/> and calls <see cref="SetOptionsOpen"/> while it is open. When the date changes
/// while the header is on screen (a new day), the old date fades out and the new one fades in lit in the accent colour with a soft glow,
/// then settles back over a few seconds (owner 2026-11-29; with Animations Off it just changes).
/// </summary>
public partial class PageHeader : UserControl
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<PageHeader, string>(nameof(Title), string.Empty);

    public static readonly StyledProperty<string> DateProperty = AvaloniaProperty.Register<PageHeader, string>(nameof(Date), string.Empty);

    public static readonly StyledProperty<object?> ActionsProperty = AvaloniaProperty.Register<PageHeader, object?>(nameof(Actions));

    public static readonly StyledProperty<object?> SearchProperty = AvaloniaProperty.Register<PageHeader, object?>(nameof(Search));

    public static readonly StyledProperty<bool> FadesOptionsProperty = AvaloniaProperty.Register<PageHeader, bool>(nameof(FadesOptions));

    /// <summary>A click on the Options button.</summary>
    public static readonly RoutedEvent<RoutedEventArgs> OptionsRequestedEvent =
        RoutedEvent.Register<PageHeader, RoutedEventArgs>(nameof(OptionsRequested), RoutingStrategies.Bubble);

    private const string OpenClass = "open";

    // idleFade lights a control while it carries this class (Themes/AbStyles.axaml).
    private const string OnClass = "on";

    private const string IdleFadeClass = "idleFade";

    // The new day's date: lit in the accent colour (Themes/AbStyles.axaml) while it glows.
    private const string NewDayClass = "newDay";

    private static readonly TimeSpan NewDayOut = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan NewDayIn = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan NewDayLit = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan NewDaySettle = TimeSpan.FromMilliseconds(3000);
    private const double GlowOpacity = 0.85;

    private CancellationTokenSource? _newDay;

    /// <summary>
    /// The pages whose header lines up (owner 2026-11-29): the title, the date and the row's height match on each, so switching tabs
    /// leaves them in place. Plan gets its own header in its redesign.
    /// </summary>
    public static readonly IReadOnlyList<string> AlignedTitles = ["Today", "Tasks", "Goals"];

    public PageHeader()
    {
        InitializeComponent();
        Row.TitlePart = TitleText;
        Row.AlignedTitles = AlignedTitles;
        Row.DatePart = DateText;
        Row.SearchPart = SearchHost;
        Row.ActionsPart = ActionsHost;
        Row.OptionsPart = OptionsButton;
        SearchHost.IsVisible = false;
        ShowTitle();
    }

    /// <summary>The page's name ("Tasks").</summary>
    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Today's date after the title ("Tuesday · Nov 24", <see cref="ViewModels.PageDateText"/>).</summary>
    public string Date
    {
        get => GetValue(DateProperty);
        set => SetValue(DateProperty, value);
    }

    /// <summary>The page's own header controls, between the date and Options.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    /// <summary>The page's search box, before its own controls: 300 wide, narrowing to 140 once the date is as short as it gets.</summary>
    public object? Search
    {
        get => GetValue(SearchProperty);
        set => SetValue(SearchProperty, value);
    }

    /// <summary>The Options button rests faint until hovered, focused or open ("Fade controls you're not using"; Tasks).</summary>
    public bool FadesOptions
    {
        get => GetValue(FadesOptionsProperty);
        set => SetValue(FadesOptionsProperty, value);
    }

    public event EventHandler<RoutedEventArgs>? OptionsRequested
    {
        add => AddHandler(OptionsRequestedEvent, value);
        remove => RemoveHandler(OptionsRequestedEvent, value);
    }

    /// <summary>The Options button: the page's Options menu opens under it, aligned to its right edge.</summary>
    public Control OptionsAnchor => OptionsButton;

    /// <summary>The page's name as drawn (a tab switch fades it, <see cref="PageTitleSwap"/>).</summary>
    public TextBlock TitleBlock => TitleText;

    /// <summary>The date as drawn.</summary>
    public TextBlock DateBlock => DateText;

    /// <summary>The Options button looks pressed while its menu is open.</summary>
    public void SetOptionsOpen(bool open)
    {
        OptionsButton.Classes.Set(OpenClass, open);
        OptionsButton.Classes.Set(OnClass, open);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DateProperty && change.OldValue is string { Length: > 0 } before && Date.Length > 0 && before != Date
            && IsEffectivelyVisible && Motion.Current is { IsOn: true } motion)
        {
            GreetNewDay(motion);
        }
        else if (change.Property == TitleProperty || change.Property == DateProperty)
        {
            EndNewDay();
            ShowTitle();
        }
        else if (change.Property == ActionsProperty)
        {
            ActionsHost.Content = Actions;
        }
        else if (change.Property == SearchProperty)
        {
            SearchHost.Content = Search;
            SearchHost.IsVisible = Search is not null;
        }
        else if (change.Property == FadesOptionsProperty)
        {
            OptionsButton.Classes.Set(IdleFadeClass, FadesOptions);
        }
    }

    private void ShowTitle()
    {
        TitleText.Text = Title;
        DateText.Text = Date;
        DateText.IsVisible = Date.Length > 0;
        // "Saturday, Nov 28th" shortens to "Saturday, …" before the search narrows.
        int comma = Date.IndexOf(ViewModels.PageDateText.Separator, StringComparison.Ordinal);
        Row.DateMinText = comma > 0 ? Date[..comma] + ViewModels.PageDateText.Separator + "…" : Date;
        Row.InvalidateMeasure();
        string name = Title.Length > 0 ? Title + " options" : "Options";
        AutomationProperties.SetName(OptionsButton, name);
    }

    // The date changed on screen: the old one fades out, the new one fades in lit and glowing, stays lit a moment, then settles.
    private async void GreetNewDay(Motion motion)
    {
        EndNewDay();
        var run = new CancellationTokenSource();
        _newDay = run;
        CancellationToken token = run.Token;
        var glow = new DropShadowEffect { OffsetX = 0, OffsetY = 0, BlurRadius = 14, Color = AccentColor(), Opacity = 0 };
        try
        {
            DateText.Opacity = 0;
            await Fade(Visual.OpacityProperty, 1, 0, motion.Scale(NewDayOut)).RunAsync(DateText, token);
            token.ThrowIfCancellationRequested();

            ShowTitle();
            DateText.Classes.Set(NewDayClass, true);
            DateText.Effect = glow;
            DateText.Opacity = 1;
            glow.Opacity = GlowOpacity;
            TimeSpan fadeIn = motion.Scale(NewDayIn);
            await Task.WhenAll(
                Fade(Visual.OpacityProperty, 0, 1, fadeIn).RunAsync(DateText, token),
                Fade(DropShadowEffect.OpacityProperty, 0, GlowOpacity, fadeIn).RunAsync(glow, token));
            token.ThrowIfCancellationRequested();
            await Task.Delay(motion.Scale(NewDayLit), token);

            // Back to the usual colour, the glow fading with it.
            TimeSpan settle = motion.Scale(NewDaySettle);
            DateText.Transitions = [new BrushTransition { Property = TextBlock.ForegroundProperty, Duration = settle, Easing = new SineEaseInOut() }];
            DateText.Classes.Set(NewDayClass, false);
            glow.Opacity = 0;
            await Fade(DropShadowEffect.OpacityProperty, GlowOpacity, 0, settle).RunAsync(glow, token);
        }
        catch (Exception)
        {
            // Cut short (another change, the header hidden): the date shows as usual at once.
        }
        finally
        {
            if (_newDay == run)
            {
                _newDay = null;
                ClearNewDay();
            }
        }
    }

    // Stops a new-day greeting under way; the date shows as usual.
    private void EndNewDay()
    {
        if (_newDay is { } run)
        {
            _newDay = null;
            run.Cancel();
            ClearNewDay();
        }
    }

    private void ClearNewDay()
    {
        DateText.Transitions = null;
        DateText.Classes.Set(NewDayClass, false);
        DateText.Effect = null;
        DateText.Opacity = 1;
        if (DateText.Text != Date)
        {
            ShowTitle();
        }
    }

    private Color AccentColor() =>
        this.TryFindResource("Ab.Accent", ActualThemeVariant, out object? value) && value is ISolidColorBrush brush ? brush.Color : Colors.Transparent;

    private static Animation Fade(AvaloniaProperty property, double from, double to, TimeSpan duration) => new()
    {
        Duration = duration,
        Easing = new CubicEaseOut(),
        FillMode = FillMode.None,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, from) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, to) } },
        },
    };

    private void OnOptionsClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs(OptionsRequestedEvent, this));
    }
}
