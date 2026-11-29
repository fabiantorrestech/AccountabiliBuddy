using AccountabiliBuddy.App.Services;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;

namespace AccountabiliBuddy.App.Controls;

/// <summary>
/// The page title's fade on a tab switch (owner 2026-11-29): the old page's title and date fade out where they were, as a copy drawn over
/// the new page (the pages themselves switch at once), then the new page's title and date fade in. Every <see cref="PageHeader"/> sits at
/// the same place, so the title seems to change in place. Speeds follow Settings › Animations; with Animations Off nothing fades.
/// </summary>
public sealed class PageTitleSwap
{
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(180);

    private readonly Canvas _layer;
    private readonly TextBlock _title;
    private readonly TextBlock _date;
    private CancellationTokenSource? _run;

    /// <param name="layer">Drawn over the pages, taking no clicks; it holds <paramref name="title"/> and <paramref name="date"/>.</param>
    public PageTitleSwap(Canvas layer, TextBlock title, TextBlock date)
    {
        _layer = layer;
        _title = title;
        _date = date;
        _layer.IsVisible = false;
    }

    /// <summary>
    /// Switches pages through <paramref name="show"/> (which shows the new page at once) and fades the titles: <paramref name="outgoing"/>'s
    /// out, then <paramref name="incoming"/>'s in. Either may be null (a page without the header: then only the other fades).
    /// </summary>
    public void Switch(PageHeader? outgoing, PageHeader? incoming, Action show)
    {
        _run?.Cancel();
        _run = null;
        _layer.IsVisible = false;
        Motion? motion = Motion.Current;
        if (motion is not { IsOn: true } || outgoing is null && incoming is null)
        {
            show();
            return;
        }

        bool copied = outgoing is not null && Copy(outgoing);
        show();
        var run = new CancellationTokenSource();
        _run = run;
        TimeSpan fadeOut = copied ? motion.Scale(FadeOut) : TimeSpan.Zero;
        TimeSpan fadeIn = motion.Scale(FadeIn);
        if (copied)
        {
            RunOut(fadeOut, run);
        }

        if (incoming is not null)
        {
            Animation fade = InAfter(fadeOut, fadeIn);
            _ = RunSafely(fade, incoming.TitleBlock, run.Token);
            _ = RunSafely(fade, incoming.DateBlock, run.Token);
        }
    }

    // The outgoing title and date, as drawn, onto the layer at the same place. False when there is nothing to copy.
    private bool Copy(PageHeader outgoing)
    {
        TextBlock title = outgoing.TitleBlock;
        TextBlock date = outgoing.DateBlock;
        if (!title.IsEffectivelyVisible || title.TranslatePoint(default, _layer) is not { } titleAt)
        {
            return false;
        }

        _title.Text = title.Text;
        Canvas.SetLeft(_title, titleAt.X);
        Canvas.SetTop(_title, titleAt.Y);
        _date.IsVisible = false;
        if (date.IsEffectivelyVisible && date.TranslatePoint(default, _layer) is { } dateAt)
        {
            _date.Text = date.Text;
            // The same width, so a shortened date ("Sunday, …") stays shortened.
            _date.Width = date.Bounds.Width;
            Canvas.SetLeft(_date, dateAt.X);
            Canvas.SetTop(_date, dateAt.Y);
            _date.IsVisible = true;
        }

        _layer.Opacity = 1;
        _layer.IsVisible = true;
        return true;
    }

    private async void RunOut(TimeSpan duration, CancellationTokenSource run)
    {
        await RunSafely(Fade(1, 0, duration), _layer, run.Token);
        if (_run == run || _run is null)
        {
            _layer.IsVisible = false;
        }
    }

    private static async Task RunSafely(Animation animation, Animatable target, CancellationToken token)
    {
        try
        {
            await animation.RunAsync(target, token);
        }
        catch (Exception)
        {
            // A cut-short fade leaves the title as it is without the animation: fully shown.
        }
    }

    private static Animation Fade(double from, double to, TimeSpan duration) => new()
    {
        Duration = duration,
        Easing = new CubicEaseOut(),
        FillMode = FillMode.None,
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, from) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, to) } },
        },
    };

    // Hidden while the old title fades out, then in: one animation, so the new title never shows before its turn.
    private static Animation InAfter(TimeSpan wait, TimeSpan duration)
    {
        TimeSpan total = wait + duration;
        double start = total > TimeSpan.Zero ? wait / total : 0;
        return new Animation
        {
            Duration = total,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0.0) } },
                new KeyFrame { Cue = new Cue(start), Setters = { new Setter(Visual.OpacityProperty, 0.0) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1.0) } },
            },
        };
    }
}
